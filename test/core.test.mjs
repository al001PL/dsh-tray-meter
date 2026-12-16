import test from 'node:test'
import assert from 'node:assert/strict'
import {
  PRICE_FLASH,
  PRICE_PRO,
  addAssistantUsage,
  applyBalanceObservation,
  beijingDateKey,
  emptyUsageStats,
  isPeakBeijing,
  normalizeTimestamp,
  peakInfo,
  priceForModel,
} from '../core.js'

const atBeijing = (iso) => Date.parse(iso)

test('official flash and pro price tables are selected by model', () => {
  assert.equal(priceForModel('deepseek-flash'), PRICE_FLASH)
  assert.equal(priceForModel('deepseek-v4-pro'), PRICE_PRO)
  assert.equal(priceForModel('deepseek-v4-flash'), PRICE_FLASH)
  assert.equal(priceForModel('some-other-model'), null)
})

test('peak hours and weekends/holidays follow Beijing time', () => {
  assert.equal(isPeakBeijing(atBeijing('2026-12-16T02:00:00Z')), true)   // Wed 10:00 Beijing
  assert.equal(isPeakBeijing(atBeijing('2026-12-16T04:00:00Z')), false)  // Wed 12:00 Beijing
  assert.equal(isPeakBeijing(atBeijing('2026-12-16T06:00:00Z')), true)   // Wed 14:00 Beijing
  assert.equal(isPeakBeijing(atBeijing('2026-12-16T10:00:00Z')), false)  // Wed 18:00 Beijing
  assert.equal(isPeakBeijing(atBeijing('2026-12-19T02:00:00Z')), false)  // Sat 10:00 Beijing
  assert.equal(isPeakBeijing(atBeijing('2026-10-01T02:00:00Z')), false)  // National Day 10:00
})

test('Beijing day key crosses UTC midnight correctly', () => {
  assert.equal(beijingDateKey(atBeijing('2026-12-15T16:30:00Z')), '2026-12-16')
  assert.equal(beijingDateKey(atBeijing('2026-12-16T15:59:59Z')), '2026-12-16')
  assert.equal(beijingDateKey(atBeijing('2026-12-16T16:00:00Z')), '2026-12-17')
})

test('peakInfo finds the next boundary across lunch, evenings and weekends', () => {
  const morning = peakInfo(atBeijing('2026-12-16T02:00:00Z')) // Wed 10:00
  assert.equal(morning.isPeak, true)
  assert.equal(morning.label, '峰时')
  assert.equal(morning.nextChangeAt, atBeijing('2026-12-16T04:00:00Z')) // Wed 12:00
  assert.equal(morning.remainingMs, 2 * 3_600_000)

  const evening = peakInfo(atBeijing('2026-12-16T12:22:00Z')) // Wed 20:22
  assert.equal(evening.isPeak, false)
  assert.equal(evening.nextChangeAt, atBeijing('2026-12-17T01:00:00Z')) // Thu 09:00
  assert.equal(evening.remainingMs, 12 * 3_600_000 + 38 * 60_000)

  const fridayEvening = peakInfo(atBeijing('2026-12-18T10:30:00Z')) // Fri 18:30
  assert.equal(fridayEvening.isPeak, false)
  assert.equal(fridayEvening.nextChangeAt, atBeijing('2026-12-21T01:00:00Z')) // Mon 09:00

  const brief = peakInfo(atBeijing('2026-12-16T03:59:30Z')) // Wed 11:59:30
  assert.equal(brief.remainingMs, 30_000)
  assert.equal(brief.nextChangeAt, atBeijing('2026-12-16T04:00:00Z'))
})

test('peakInfo treats statutory holidays as all-day off-peak', () => {
  const holiday = peakInfo(atBeijing('2026-10-01T02:00:00Z')) // National Day 10:00
  assert.equal(holiday.isPeak, false)
  assert.equal(holiday.label, '谷时')
  assert.equal(holiday.nextChangeAt, atBeijing('2026-10-08T01:00:00Z')) // Oct 8, 09:00
})

test('flash off-peak usage: cache hit 0.02, miss 1, output 4 per million', () => {
  const stats = emptyUsageStats()
  addAssistantUsage(stats, {
    type: 'assistant/message',
    time: atBeijing('2026-12-16T12:00:00Z'), // 20:00 Beijing, off-peak
    data: {
      usage: { inputTokens: 1_000_000, outputTokens: 1_000_000, cacheReadTokens: 1_000_000, reasoningTokens: 300_000 },
      message: { source: { model: 'deepseek-flash' } },
    },
  })
  assert.equal(stats.tokens, 3_000_000)
  assert.equal(stats.reasoningTokens, 300_000)
  assert.ok(Math.abs(stats.cost - 5.02) < 1e-9)
})

test('peak doubles the flash price and pro is three times flash', () => {
  const peak = emptyUsageStats()
  addAssistantUsage(peak, {
    time: atBeijing('2026-12-16T02:00:00Z'), // 10:00 Beijing, peak
    data: { usage: { inputTokens: 1_000_000, outputTokens: 1_000_000 }, message: { source: { model: 'deepseek-flash' } } },
  })
  assert.ok(Math.abs(peak.cost - 10) < 1e-9)
  const pro = emptyUsageStats()
  addAssistantUsage(pro, {
    time: atBeijing('2026-12-16T12:00:00Z'),
    data: { usage: { inputTokens: 1_000_000, outputTokens: 1_000_000 }, message: { source: { model: 'deepseek-v4-pro' } } },
  })
  assert.ok(Math.abs(pro.cost - 18) < 1e-9)
})

test('unknown models still count tokens but are marked unpriced', () => {
  const stats = emptyUsageStats()
  addAssistantUsage(stats, {
    time: 1_800_000_000_000,
    data: { usage: { inputTokens: 100, outputTokens: 20 }, message: { source: { model: 'other-provider/model' } } },
  })
  assert.equal(stats.tokens, 120)
  assert.equal(stats.unpricedTokens, 120)
  assert.equal(stats.cost, 0)
})

test('balance decreases add spend, increases do not reduce it', () => {
  const now = atBeijing('2026-12-16T12:00:00Z')
  let ledger = applyBalanceObservation(null, 20, 'CNY', now, 1.5)
  assert.equal(ledger.todaySpent, 1.5)
  ledger = applyBalanceObservation(ledger, 19.75, 'CNY', now + 20_000)
  assert.equal(ledger.todaySpent, 1.75)
  ledger = applyBalanceObservation(ledger, 29.75, 'CNY', now + 40_000)
  assert.equal(ledger.todaySpent, 1.75)
  assert.equal(ledger.lastBalance, 29.75)
})

test('a new Beijing day resets spend to the supplied seed', () => {
  const day1 = atBeijing('2026-12-16T12:00:00Z')
  let ledger = applyBalanceObservation(null, 20, 'CNY', day1, 0)
  ledger = applyBalanceObservation(ledger, 18, 'CNY', day1 + 60_000)
  assert.equal(ledger.todaySpent, 2)
  const day2 = atBeijing('2026-12-16T16:05:00Z') // 00:05 Beijing next day
  ledger = applyBalanceObservation(ledger, 18, 'CNY', day2, 0.25)
  assert.equal(ledger.date, '2026-12-17')
  assert.equal(ledger.todaySpent, 0.25)
  assert.equal(ledger.lastBalance, 18)
})

test('second-granularity timestamps are normalized to milliseconds', () => {
  assert.equal(normalizeTimestamp(1_800_000_000), 1_800_000_000_000)
  assert.equal(normalizeTimestamp(1_800_000_000_000), 1_800_000_000_000)
})
