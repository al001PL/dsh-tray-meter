// Pure accounting helpers shared by the host plugin and its tests.

// CNY per one million tokens: [off-peak, peak].
// Source: DeepSeek API Docs — Models & Pricing, checked 2026-12-16.
export const PRICE_FLASH = { hit: [0.02, 0.04], miss: [1, 2], out: [4, 8] }
export const PRICE_PRO = { hit: [0.15, 0.30], miss: [4.5, 9.0], out: [13.5, 27.0] }

// Public holidays for the 2026 pricing calendar (Beijing time, all-day off-peak).
export const HOLIDAYS_2026 = new Set([
  '2026-01-01', '2026-01-02', '2026-01-03',
  '2026-02-15', '2026-02-16', '2026-02-17', '2026-02-18', '2026-02-19',
  '2026-02-20', '2026-02-21', '2026-02-22', '2026-02-23',
  '2026-04-04', '2026-04-05', '2026-04-06',
  '2026-05-01', '2026-05-02', '2026-05-03', '2026-05-04', '2026-05-05',
  '2026-06-19', '2026-06-20', '2026-06-21',
  '2026-09-25', '2026-09-26', '2026-09-27',
  '2026-10-01', '2026-10-02', '2026-10-03', '2026-10-04', '2026-10-05', '2026-10-06', '2026-10-07',
])

const BEIJING_OFFSET_MS = 8 * 60 * 60 * 1000

export function beijingDateKey(ms = Date.now()) {
  return new Date(Number(ms) + BEIJING_OFFSET_MS).toISOString().slice(0, 10)
}

export function isPeakBeijing(ms = Date.now()) {
  const d = new Date(Number(ms) + BEIJING_OFFSET_MS)
  const dow = d.getUTCDay()
  const day = d.toISOString().slice(0, 10)
  if (dow === 0 || dow === 6) return false
  if (HOLIDAYS_2026.has(day)) return false
  const hour = d.getUTCHours()
  return (hour >= 9 && hour < 12) || (hour >= 14 && hour < 18)
}

// Returns the current pricing period and the next Beijing hour at which it flips.
export function peakInfo(now = Date.now()) {
  const current = isPeakBeijing(now)
  let boundary = Math.floor((now + BEIJING_OFFSET_MS) / 3_600_000) * 3_600_000 + 3_600_000 - BEIJING_OFFSET_MS
  for (let i = 0; i < 24 * 21; i++) {
    if (isPeakBeijing(boundary) !== current) {
      return {
        isPeak: current,
        label: current ? '峰时' : '谷时',
        nextChangeAt: boundary,
        nextIsPeak: !current,
        remainingMs: Math.max(0, boundary - now),
      }
    }
    boundary += 3_600_000
  }
  return {
    isPeak: current,
    label: current ? '峰时' : '谷时',
    nextChangeAt: null,
    nextIsPeak: null,
    remainingMs: null,
  }
}

export function priceForModel(model) {
  const m = String(model || '').toLowerCase()
  if (m.includes('deepseek-v4-pro') || m.includes('deepseek-pro')) return PRICE_PRO
  if (m.includes('deepseek-flash') || m.includes('deepseek-v4-flash') || m.includes('deepseek-v4-flash-vision-exp')) return PRICE_FLASH
  return null
}

export function emptyUsageStats() {
  return {
    tokens: 0,
    inputTokens: 0,
    outputTokens: 0,
    cacheReadTokens: 0,
    cacheWriteTokens: 0,
    reasoningTokens: 0,
    cost: 0,
    unpricedTokens: 0,
    lastAt: 0,
    model: '',
  }
}

function finiteNonNegative(value) {
  const n = Number(value)
  return Number.isFinite(n) && n > 0 ? n : 0
}

export function normalizeTimestamp(value) {
  const n = Number(value)
  if (!Number.isFinite(n) || n <= 0) return Date.now()
  return n < 1e11 ? n * 1000 : n
}

// DSH's usage.outputTokens includes reasoningTokens and inputTokens excludes cache reads.
// Adds the usage carried by one committed assistant/message event to stats.
export function addAssistantUsage(stats, event) {
  const data = event && event.data
  const usage = data && data.usage
  if (!usage || typeof usage !== 'object') return stats
  const input = finiteNonNegative(usage.inputTokens)
  const output = finiteNonNegative(usage.outputTokens)
  const cacheRead = finiteNonNegative(usage.cacheReadTokens)
  const cacheWrite = finiteNonNegative(usage.cacheWriteTokens)
  const reasoning = finiteNonNegative(usage.reasoningTokens)
  const total = input + output + cacheRead + cacheWrite
  const model = String((data.message && data.message.source && data.message.source.model) || '')
  const at = normalizeTimestamp(event.time)
  const price = priceForModel(model)

  stats.inputTokens += input
  stats.outputTokens += output
  stats.cacheReadTokens += cacheRead
  stats.cacheWriteTokens += cacheWrite
  stats.reasoningTokens += reasoning
  stats.tokens += total
  stats.lastAt = Math.max(stats.lastAt || 0, at)
  if (model) stats.model = model

  if (price) {
    const tier = isPeakBeijing(at) ? 1 : 0
    stats.cost += (cacheRead * price.hit[tier] + (input + cacheWrite) * price.miss[tier] + output * price.out[tier]) / 1e6
  } else {
    stats.unpricedTokens += total
  }
  return stats
}

export function round6(value) {
  return Math.round((Number(value) + Number.EPSILON) * 1e6) / 1e6
}

// Folds one balance snapshot into the day ledger. Only balance decreases are spend;
// top-ups and upward corrections update the baseline without reducing today's spend.
export function applyBalanceObservation(previous, value, currency, now, seedSpend = 0) {
  if (!Number.isFinite(value) || value < 0) throw new Error('Invalid balance')
  const day = beijingDateKey(now)
  const cur = String(currency || 'CNY').toUpperCase()
  if (!previous || previous.date !== day || previous.currency !== cur || !Number.isFinite(previous.lastBalance)) {
    return {
      version: 1,
      date: day,
      currency: cur,
      lastBalance: value,
      todaySpent: round6(finiteNonNegative(seedSpend)),
      updatedAt: now,
      seeded: finiteNonNegative(seedSpend) > 0,
    }
  }
  const drop = value < previous.lastBalance ? previous.lastBalance - value : 0
  return {
    ...previous,
    date: day,
    currency: cur,
    lastBalance: value,
    todaySpent: round6(finiteNonNegative(previous.todaySpent) + drop),
    updatedAt: now,
    seeded: false,
  }
}
