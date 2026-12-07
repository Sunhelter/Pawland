#!/usr/bin/env python3
"""生成中国大陆区县级内置对照表（ADR-0007）。

从 xiangyuecn/AreaCity-JsSpider-StatsGov 的 Release 数据出发，提取中国大陆 31 个省级
行政区的区县级封顶条目，把高德 GCJ-02 中心坐标离线转换为 WGS-84，附带全拼与简拼后
写成 TSV 并 gzip 压缩，供 Pawland.Core 以嵌入资源方式加载。

只在本机离线运行，不参与 .NET 解决方案的构建，也不进入 Pawland.sln。

用法：
    python tools/build_mainland_regions.py
    python tools/build_mainland_regions.py --release 2025.251231.260403
    python tools/build_mainland_regions.py --refresh          # 忽略缓存重新下载

依赖：
    - 解压 .7z：优先使用 PATH 中的 7z / 7za，其次使用 py7zr（pip install py7zr）。
    - 下载：仅使用标准库 urllib，尊重 HTTPS_PROXY / HTTP_PROXY 环境变量。

输出：
    src/Pawland.Core/Location/Data/mainland-regions.tsv.gz

TSV 列为：code / province / city / district / pinyin / pinyin_short / latitude / longitude。
首行为以 # 开头的列名说明，空字段表示该层级不存在（直辖市没有市级段，不设区的地级市
没有区县段）。
"""

from __future__ import annotations

import argparse
import csv
import gzip
import io
import math
import shutil
import subprocess
import sys
import tempfile
import urllib.request
from pathlib import Path

REPO = "xiangyuecn/AreaCity-JsSpider-StatsGov"
DEFAULT_RELEASE = "2025.251231.260403"

ARCHIVES = ("ok_data_level3-4.csv.7z", "ok_geo.csv.7z")
LEVEL3_CSV = "ok_data_level3.csv"
GEO_CSV = "ok_geo.csv"

# 中国大陆 31 个省级行政区的内部编号（省级节点 deep = 0）。
MAINLAND_PROVINCE_IDS = frozenset(
    {
        "11", "12", "13", "14", "15",
        "21", "22", "23",
        "31", "32", "33", "34", "35", "36", "37",
        "41", "42", "43", "44", "45", "46",
        "50", "51", "52", "53", "54",
        "61", "62", "63", "64", "65",
    }
)

# 直辖市的虚拟归集层代码：市辖区与县。这些层级的区县提升到省级下，不保留中间层。
MUNICIPALITY_AGGREGATION_CODES = frozenset({"110100", "120100", "310100", "500100", "500200"})

# GCJ-02 反解参数（克拉索夫斯基椭球）。
_GCJ_A = 6378245.0
_GCJ_EE = 0.00669342162296594323

HEADER = "#code\tprovince\tcity\tdistrict\tpinyin\tpinyin_short\tlatitude\tlongitude"


def parse_args() -> argparse.Namespace:
    root = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description="生成中国大陆区县级内置对照表。")
    parser.add_argument("--release", default=DEFAULT_RELEASE, help="Release 标签，默认 %(default)s。")
    parser.add_argument(
        "--cache-dir",
        type=Path,
        default=root / "tools" / ".cache" / "areacity",
        help="下载与解压缓存的根目录，默认 tools/.cache/areacity，其下按 Release 建子目录。",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=root / "src" / "Pawland.Core" / "Location" / "Data" / "mainland-regions.tsv.gz",
        help="输出文件路径。",
    )
    parser.add_argument("--refresh", action="store_true", help="忽略缓存，重新下载 Release 资产。")
    return parser.parse_args()


def download(url: str, target: Path) -> None:
    """下载到目标路径，先写临时文件再替换，避免中断留下半截文件。"""
    print(f"下载 {url}")
    target.parent.mkdir(parents=True, exist_ok=True)
    with urllib.request.urlopen(url, timeout=120) as response:
        payload = response.read()

    with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as handle:
        handle.write(payload)
        temp_path = Path(handle.name)

    temp_path.replace(target)
    print(f"已保存 {target}（{len(payload) / 1024:.0f} KB）")


def ensure_archives(cache_dir: Path, release: str, refresh: bool) -> None:
    for name in ARCHIVES:
        target = cache_dir / name
        if target.exists() and not refresh:
            continue

        url = f"https://github.com/{REPO}/releases/download/{release}/{name}"
        download(url, target)


def find_seven_zip() -> str | None:
    for candidate in ("7z", "7za", "7zr"):
        path = shutil.which(candidate)
        if path:
            return path

    return None


def extract_archive(archive: Path, target_dir: Path) -> None:
    """解压 .7z；优先外部 7z，缺失时使用 py7zr。"""
    target_dir.mkdir(parents=True, exist_ok=True)

    seven_zip = find_seven_zip()
    if seven_zip:
        subprocess.run(
            [seven_zip, "x", str(archive), f"-o{target_dir}", "-y"],
            check=True,
            stdout=subprocess.DEVNULL,
        )
        return

    try:
        import py7zr
    except ImportError as error:  # pragma: no cover - 仅在缺少解压工具时触发
        raise SystemExit(
            "未找到 7z 可执行文件，也未安装 py7zr。请安装 7-Zip 或执行 pip install py7zr。"
        ) from error

    with py7zr.SevenZipFile(archive) as handle:
        handle.extractall(path=target_dir)


def ensure_csv(cache_dir: Path, name: str) -> Path:
    path = cache_dir / name
    if not path.exists():
        raise SystemExit(f"缺少解压后的数据文件 {path}。")
    return path


def read_level3(path: Path) -> list[dict[str, str]]:
    with path.open(encoding="utf-8-sig", newline="") as handle:
        return list(csv.DictReader(handle))


def read_geo(path: Path) -> dict[str, tuple[float, float]]:
    """读取 internal id 到 GCJ-02 中心坐标的映射；多边形列体积庞大，不读取。"""
    csv.field_size_limit(sys.maxsize)
    coordinates: dict[str, tuple[float, float]] = {}

    with path.open(encoding="utf-8-sig", newline="") as handle:
        reader = csv.reader(handle)
        header = next(reader)
        id_index = header.index("id")
        geo_index = header.index("geo")

        for row in reader:
            parts = row[geo_index].split()
            if len(parts) != 2:
                continue
            try:
                coordinates[row[id_index]] = (float(parts[0]), float(parts[1]))
            except ValueError:
                continue

    return coordinates


def _transform_latitude(x: float, y: float) -> float:
    value = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * math.sqrt(abs(x))
    value += (20.0 * math.sin(6.0 * x * math.pi) + 20.0 * math.sin(2.0 * x * math.pi)) * 2.0 / 3.0
    value += (20.0 * math.sin(y * math.pi) + 40.0 * math.sin(y / 3.0 * math.pi)) * 2.0 / 3.0
    value += (160.0 * math.sin(y / 12.0 * math.pi) + 320.0 * math.sin(y * math.pi / 30.0)) * 2.0 / 3.0
    return value


def _transform_longitude(x: float, y: float) -> float:
    value = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * math.sqrt(abs(x))
    value += (20.0 * math.sin(6.0 * x * math.pi) + 20.0 * math.sin(2.0 * x * math.pi)) * 2.0 / 3.0
    value += (20.0 * math.sin(x * math.pi) + 40.0 * math.sin(x / 3.0 * math.pi)) * 2.0 / 3.0
    value += (150.0 * math.sin(x / 12.0 * math.pi) + 300.0 * math.sin(x / 30.0 * math.pi)) * 2.0 / 3.0
    return value


def _is_out_of_china(longitude: float, latitude: float) -> bool:
    return not (73.66 < longitude < 135.05 and 3.86 < latitude < 53.55)


def wgs84_to_gcj02(longitude: float, latitude: float) -> tuple[float, float]:
    if _is_out_of_china(longitude, latitude):
        return longitude, latitude

    delta_latitude = _transform_latitude(longitude - 105.0, latitude - 35.0)
    delta_longitude = _transform_longitude(longitude - 105.0, latitude - 35.0)

    radian_latitude = latitude / 180.0 * math.pi
    magic = math.sin(radian_latitude)
    magic = 1 - _GCJ_EE * magic * magic
    sqrt_magic = math.sqrt(magic)
    delta_latitude = (delta_latitude * 180.0) / ((_GCJ_A * (1 - _GCJ_EE)) / (magic * sqrt_magic) * math.pi)
    delta_longitude = (delta_longitude * 180.0) / (_GCJ_A / sqrt_magic * math.cos(radian_latitude) * math.pi)

    return longitude + delta_longitude, latitude + delta_latitude


def gcj02_to_wgs84(longitude: float, latitude: float) -> tuple[float, float]:
    """把高德坐标反解为 WGS-84，迭代到两次偏差小于 1e-9 度。"""
    if _is_out_of_china(longitude, latitude):
        return longitude, latitude

    target_longitude, target_latitude = longitude, latitude
    for _ in range(30):
        gcj_longitude, gcj_latitude = wgs84_to_gcj02(target_longitude, target_latitude)
        delta_longitude = gcj_longitude - longitude
        delta_latitude = gcj_latitude - latitude
        target_longitude -= delta_longitude
        target_latitude -= delta_latitude

        if abs(delta_longitude) < 1e-9 and abs(delta_latitude) < 1e-9:
            break

    return target_longitude, target_latitude


def join_pinyin(levels: list[tuple[str, str]]) -> tuple[str, str]:
    """把各级（名称、全拼）拼成整条路径的全拼与简拼。

    全拼按音节直接相连，简拼取每一级内逐字首字母（「hang zhou」得到「hz」），
    层级之间用竖线分隔，检索时按单级边界匹配，不做跨级子串包含。
    相邻同名层级只保留一次，避免直辖市出现「beijing|beijing」。
    """
    full: list[str] = []
    short: list[str] = []
    previous_name = ""

    for name, pinyin in levels:
        if name == previous_name:
            continue

        previous_name = name
        syllables = [syllable for syllable in pinyin.split() if syllable]
        if not syllables:
            continue

        full.append("".join(syllables).lower())
        short.append("".join(syllable[0] for syllable in syllables).lower())

    return "|".join(full), "|".join(short)


class Node:
    """区划数据中的一行。"""

    def __init__(self, row: dict[str, str]) -> None:
        self.id = row["id"]
        self.parent_id = row["pid"]
        self.depth = int(row["deep"])
        self.name = row["name"]
        self.full_name = row["ext_name"]
        self.code = row["ext_id"][:6]
        self.pinyin = row["pinyin"]


def build_entries(rows: list[dict[str, str]]) -> list[dict[str, object]]:
    nodes = {row["id"]: Node(row) for row in rows}
    children: dict[str, list[Node]] = {}
    for node in nodes.values():
        children.setdefault(node.parent_id, []).append(node)

    entries: list[dict[str, object]] = []

    for province_id in sorted(MAINLAND_PROVINCE_IDS, key=int):
        province = nodes.get(province_id)
        if province is None:
            raise SystemExit(f"数据中缺少省级节点 {province_id}。")

        for city in children.get(province.id, []):
            if city.depth != 1:
                continue

            districts = [
                child
                for child in children.get(city.id, [])
                if child.depth == 2 and not _is_fill_row(child, city)
            ]

            if city.code in MUNICIPALITY_AGGREGATION_CODES:
                # 直辖市的市级层只是归集，区县直接挂在省级下。
                for district in districts:
                    entries.append(_entry(province, None, district))
                continue

            if not districts:
                # 不设区的地级市与省直辖县级行政区：以市本身作为条目，不下钻乡镇。
                entries.append(_entry(province, city, None))
                continue

            for district in districts:
                entries.append(_entry(province, city, district))

    entries.sort(key=lambda item: item["code"])
    return entries


def _is_fill_row(child: Node, city: Node) -> bool:
    """判断是否为补齐层级的重复行：与上级市共用同一个六位区划代码。

    上游数据对不设区的地级市与省直辖县级行政区补了一行同码记录，个别记录的
    名称与市级写法不同（如「神农架」与「神农架林区」），因此只按代码判定。
    """
    return child.code == city.code


def _entry(province: Node, city: Node | None, district: Node | None) -> dict[str, object]:
    levels = [
        (province.name, province.pinyin),
    ]
    if city is not None:
        levels.append((city.name, city.pinyin))
    if district is not None:
        levels.append((district.name, district.pinyin))

    pinyin, pinyin_short = join_pinyin(levels)
    leaf = district or city or province

    return {
        "code": leaf.code,
        "province": province.full_name,
        "city": city.full_name if city is not None else "",
        "district": district.full_name if district is not None else "",
        "pinyin": pinyin,
        "pinyin_short": pinyin_short,
        "geo_id": leaf.id,
    }


def attach_coordinates(entries: list[dict[str, object]], geo: dict[str, tuple[float, float]]) -> None:
    missing: list[str] = []

    for entry in entries:
        coordinate = geo.get(str(entry["geo_id"]))
        if coordinate is None:
            missing.append(str(entry["code"]))
            continue

        longitude, latitude = gcj02_to_wgs84(coordinate[0], coordinate[1])
        entry["latitude"] = round(latitude, 5)
        entry["longitude"] = round(longitude, 5)

    if missing:
        raise SystemExit(f"以下条目缺少中心坐标：{', '.join(missing)}")


def write_tsv(entries: list[dict[str, object]], output: Path) -> None:
    buffer = io.StringIO()
    buffer.write(HEADER)
    buffer.write("\n")

    for entry in entries:
        buffer.write(
            "\t".join(
                [
                    str(entry["code"]),
                    str(entry["province"]),
                    str(entry["city"]),
                    str(entry["district"]),
                    str(entry["pinyin"]),
                    str(entry["pinyin_short"]),
                    f"{entry['latitude']:.5f}",
                    f"{entry['longitude']:.5f}",
                ]
            )
        )
        buffer.write("\n")

    payload = buffer.getvalue().encode("utf-8")
    output.parent.mkdir(parents=True, exist_ok=True)

    # 固定 mtime，保证同一份数据重复生成时字节一致。
    with output.open("wb") as raw:
        with gzip.GzipFile(filename="", mode="wb", fileobj=raw, mtime=0) as compressed:
            compressed.write(payload)

    print(f"已写入 {output}：{len(entries)} 条，压缩后 {output.stat().st_size / 1024:.0f} KB")


def main() -> None:
    args = parse_args()

    # 缓存按 Release 分开存放，切换版本时不会读到上一版解压出来的 CSV。
    cache_dir: Path = args.cache_dir / args.release
    cache_dir.mkdir(parents=True, exist_ok=True)

    ensure_archives(cache_dir, args.release, args.refresh)

    extracted = (cache_dir / LEVEL3_CSV, cache_dir / GEO_CSV)
    if args.refresh or not all(path.exists() for path in extracted):
        for name in ARCHIVES:
            extract_archive(cache_dir / name, cache_dir)

    rows = read_level3(ensure_csv(cache_dir, LEVEL3_CSV))
    geo = read_geo(ensure_csv(cache_dir, GEO_CSV))

    entries = build_entries(rows)
    attach_coordinates(entries, geo)
    write_tsv(entries, args.output)

    provinces = {str(item["province"]) for item in entries}
    print(f"覆盖省级行政区：{len(provinces)} 个")


if __name__ == "__main__":
    main()
