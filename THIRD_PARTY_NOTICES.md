# 第三方声明（THIRD_PARTY_NOTICES）

Pawland 在设计阶段参考了以下采用 MIT 许可的开源项目。**当前仓库尚未包含或改编任何第三方源代码**；一旦引入或改编其代码与算法，必须保留原始版权声明，并在本文件中补充实际使用范围。

## 参考项目

### xiaotang-daozai

- 仓库：<https://github.com/Renly1994/xiaotang-daozai>
- 许可：MIT License
- 版权：Copyright (c) xiaotang-daozai 原作者
- 参考范围：灵动岛核心交互、弹簧形变手感、非激活窗口与点击穿透方案；Phase 2 信息胶囊中 `DevToolsActivePort` 远程调试连接思路、和风天气专属 Host 校验与月度请求计数保护、WorkBuddy 积分汇总接口路径参考、Gemini Web 额度 GraphQL 接口方案（`/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery` 端点、`query_signature`／`variables` 查询串与 `data.viewer.rpcs.getUsageInfo.pools[]` 字段路径；该项目同时注明其 Gemini 方案源自 CodexBar）。设置窗口「AI 额度采集」页的交互组织（五源独立开关、单源连接与断开、浏览器远程调试引导的位置与措辞）也参考了该项目。本仓库只复用上述协议事实（地址、参数与字段路径）与交互信息架构，不含对方的源代码、样式表或静态资源；未引入 Antigravity CLI，Antigravity 仍走纯 Web 采集。

### 7paws

- 仓库：<https://github.com/7wdn/7paws>
- 许可：MIT License
- 版权：Copyright (c) 7paws 原作者
- 参考范围：小猫的造型比例、配色与关节动作参数；仓库不包含其源代码与静态资源

### AreaCity-JsSpider-StatsGov

- 仓库：<https://github.com/xiangyuecn/AreaCity-JsSpider-StatsGov>
- 许可：MIT License
- 版权：Copyright (c) xiangyuecn
- 使用范围：中国大陆 31 个省级行政区区县级行政区划名称、代码、拼音与中心坐标数据来源于该项目 Release 发布数据（`ok_data_level3-4.csv` 与 `ok_geo.csv`），经离线脚本清洗层级并将高德 `GCJ-02` 坐标转换为 `WGS-84` 后生成精简内置对照表嵌入 `Pawland.Core`（不含边界多边形与乡镇数据）。

## MIT License 正文

引入第三方代码时，被复用部分的 MIT 许可正文必须在对应目录保留，其条款与本仓库 [LICENSE](./LICENSE) 相同：

> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
