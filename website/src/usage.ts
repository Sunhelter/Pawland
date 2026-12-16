export type UsageTone = 'normal' | 'warning' | 'danger'

/** 按 DESIGN.md 三档模型用量语义色判定色调：正常 < 80%，警戒 80%–99%，耗尽 ≥ 100% */
export function resolveUsageTone(...values: number[]): UsageTone {
  if (values.some((value) => value >= 100)) return 'danger'
  if (values.some((value) => value >= 80)) return 'warning'
  return 'normal'
}
