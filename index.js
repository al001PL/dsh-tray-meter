import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { spawn } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { createHash } from 'node:crypto'
import {
  addAssistantUsage,
  applyBalanceObservation,
  beijingDateKey,
  emptyUsageStats,
  normalizeTimestamp,
  peakInfo,
  round6,
} from './core.js'

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const BALANCE_POLL_MS = 20_000
const HEARTBEAT_MS = 2_000
const REFRESH_WATCH_MS = 1_000

function writeJsonAtomic(file, value) {
  const tmp = `${file}.tmp-${process.pid}`
  fs.writeFileSync(tmp, JSON.stringify(value), 'utf8')
  try {
    fs.renameSync(tmp, file)
  } catch (firstError) {
    try {
      fs.rmSync(file, { force: true })
      fs.renameSync(tmp, file)
    } catch (secondError) {
      try { fs.rmSync(tmp, { force: true }) } catch {}
      throw secondError
    }
  }
}

export function apply(ctx) {
  const dshHome = process.env.DSH_HOME || path.join(os.homedir(), '.dsh')
  const stateDir = process.env.DSH_TRAY_METER_HOME || path.join(dshHome, 'tray-meter')
  const stateFile = path.join(stateDir, 'state.json')
  const ledgerFile = path.join(stateDir, 'ledger.json')
  const refreshFile = path.join(stateDir, 'refresh.request')
  const logFile = path.join(stateDir, 'host.log')
  const exePath = path.join(__dirname, 'bin', 'dsh-tray-meter.exe')
  const stopFile = path.join(stateDir, 'stop.request')
  try { fs.mkdirSync(stateDir, { recursive: true }) } catch {}

  ctx.effect(() => {
    let disposed = false
    let child = null
    let balanceInFlight = null
    const timers = []
    const disposers = []

    let ledger = loadLedger()
    let lastBalance = null
    let lastCurrency = 'CNY'
    let lastRecharge = null
    let lastBonus = null
    let lastBalanceAt = null
    let status = 'starting'
    let message = '正在读取账户余额…'
    let usageUrl = ''
    let topUpUrl = ''
    let activeSessionId = null
    const sessionStats = new Map()

    function logHost(text) {
      try {
        if (fs.existsSync(logFile) && fs.statSync(logFile).size > 200_000) fs.writeFileSync(logFile, '', 'utf8')
        fs.appendFileSync(logFile, `${new Date().toISOString()} ${text}\n`, 'utf8')
      } catch {}
    }

    function loadLedger() {
      try {
        if (!fs.existsSync(ledgerFile)) return null
        const value = JSON.parse(fs.readFileSync(ledgerFile, 'utf8'))
        if (value && value.version === 1 && typeof value.date === 'string' && Number.isFinite(value.lastBalance)) return value
        logHost('ledger.json has an unexpected shape; starting a fresh ledger')
        return null
      } catch (error) {
        logHost(`ledger.json could not be read: ${String(error?.message || error)}`)
        return null
      }
    }

    function readWhaleSeed(day, currency) {
      if (currency !== 'CNY') return null
      try {
        const file = path.join(dshHome, '.dshw-usage.json')
        if (!fs.existsSync(file)) return null
        const value = JSON.parse(fs.readFileSync(file, 'utf8'))
        if (!value || value.date !== day) return null
        const spend = Number(value.todayUsage)
        return Number.isFinite(spend) && spend >= 0 ? spend : null
      } catch {
        return null
      }
    }

    function observeBalance(value, currency) {
      const now = Date.now()
      const day = beijingDateKey(now)
      let seed = 0
      if (!ledger || ledger.date !== day || ledger.currency !== currency) {
        const carried = readWhaleSeed(day, currency)
        if (carried !== null) seed = carried
      }
      ledger = applyBalanceObservation(ledger, value, currency, now, seed)
      try {
        writeJsonAtomic(ledgerFile, ledger)
      } catch (error) {
        logHost(`ledger.json could not be saved: ${String(error?.message || error)}`)
      }
    }

    function titleFor(session) {
      try {
        const service = typeof ctx.get === 'function' ? ctx.get('sessionTitle') : null
        if (service && typeof service.get === 'function' && session) {
          const snapshot = service.get(session)
          const title = typeof snapshot === 'string' ? snapshot : (snapshot && (snapshot.title || snapshot.text))
          if (title) return String(title).trim().slice(0, 80)
        }
      } catch {}
      try {
        return String(session?.title || session?.name || '').trim().slice(0, 80)
      } catch {
        return ''
      }
    }

    function modelOfEvent(event) {
      const data = event?.data
      if (!data || typeof data !== 'object') return ''
      if (event.type === 'assistant/message') return String(data.message?.source?.model || '')
      if (event.type === 'request/header') return String(data.header?.config?.model || '')
      if (event.type === 'request/context') return String(data.model || '')
      return ''
    }

    function isAuxiliarySession(session) {
      try {
        const header = session?.header || {}
        if (header.origin === 'subagent' || header.origin === 'side') return true
        if (Number(header.delegationDepth) > 0) return true
      } catch {}
      return false
    }

    function absorbEvent(stats, event, includeUsage) {
      if (!event) return
      if (includeUsage && event.type === 'assistant/message') addAssistantUsage(stats, event)
      const model = modelOfEvent(event)
      if (model) stats.model = model
      if (event.type === 'session/title' && event.data?.title) {
        stats.title = String(event.data.title).trim().slice(0, 80)
      }
      if (event.type !== 'session/title') {
        stats.lastAt = Math.max(stats.lastAt || 0, normalizeTimestamp(event.time))
      }
    }

    function ensureSession(session, skipSeq) {
      const sid = String(session.id)
      const existing = sessionStats.get(sid)
      if (existing) return existing
      const stats = emptyUsageStats()
      stats.id = sid
      stats.auxiliary = isAuxiliarySession(session)
      stats.title = titleFor(session)
      stats.model = ''
      let events = []
      try { events = session.ownEvents() || [] } catch (error) { logHost(`session scan failed: ${String(error?.message || error)}`) }
      for (const event of events) {
        if (skipSeq !== undefined && skipSeq !== null && event && event.seq === skipSeq) continue
        absorbEvent(stats, event, true)
      }
      sessionStats.set(sid, stats)
      return stats
    }

    function scanLiveSessions() {
      let live = []
      try {
        const service = typeof ctx.get === 'function' ? ctx.get('sessions') : null
        if (service && typeof service.list === 'function') live = service.list() || []
      } catch (error) {
        logHost(`live session list unavailable: ${String(error?.message || error)}`)
      }
      let newestAt = -1
      for (const session of live) {
        try {
          const stats = ensureSession(session)
          if (stats.auxiliary) continue
          if (stats.lastAt >= newestAt) {
            newestAt = stats.lastAt
            activeSessionId = stats.id
          }
        } catch (error) {
          logHost(`session initialization failed: ${String(error?.message || error)}`)
        }
      }
    }

    function onSessionEvent(session, event) {
      if (disposed || !session || !event) return
      try {
        const sid = String(session.id)
        const wasKnown = sessionStats.has(sid)
        const stats = wasKnown ? sessionStats.get(sid) : ensureSession(session, event.seq)
        absorbEvent(stats, event, true)
        if (!stats.auxiliary) activeSessionId = sid
        publishState()
      } catch (error) {
        logHost(`session event handling failed: ${String(error?.message || error)}`)
      }
    }

    function currentSessionView() {
      const stats = activeSessionId ? sessionStats.get(activeSessionId) : null
      if (!stats) return null
      const cost = stats.tokens === 0
        ? 0
        : (stats.unpricedTokens > 0 && stats.cost === 0 ? null : round6(stats.cost))
      return {
        id: stats.id,
        title: stats.title || '',
        model: stats.model || '',
        tokens: stats.tokens,
        inputTokens: stats.inputTokens,
        outputTokens: stats.outputTokens,
        cacheReadTokens: stats.cacheReadTokens,
        cacheWriteTokens: stats.cacheWriteTokens,
        reasoningTokens: stats.reasoningTokens,
        cost,
        costPartial: stats.unpricedTokens > 0 && stats.cost > 0,
        unpricedTokens: stats.unpricedTokens,
        lastAt: stats.lastAt,
      }
    }

    function publishState() {
      if (disposed) return
      const now = Date.now()
      const today = beijingDateKey(now)
      const ledgerIsToday = !!ledger && ledger.date === today
      const period = peakInfo(now)
      const state = {
        schema: 1,
        updatedAt: now,
        heartbeatAt: now,
        balanceUpdatedAt: lastBalanceAt,
        status,
        message,
        balance: lastBalance,
        currency: lastCurrency,
        recharge: lastRecharge,
        bonus: lastBonus,
        todaySpent: ledgerIsToday ? ledger.todaySpent : 0,
        todayDate: today,
        todayIsSeed: ledgerIsToday ? !!ledger.seeded : false,
        ledgerUpdatedAt: ledgerIsToday ? ledger.updatedAt : null,
        peakNow: period.isPeak,
        peak: period,
        session: currentSessionView(),
        usageUrl,
        topUpUrl,
        pid: process.pid,
      }
      try {
        writeJsonAtomic(stateFile, state)
      } catch (error) {
        logHost(`state.json could not be saved: ${String(error?.message || error)}`)
      }
    }

    function setFailure(nextStatus, nextMessage) {
      status = nextStatus
      message = nextMessage
      publishState()
    }

    function refreshBalance(reason = 'auto') {
      if (disposed) return Promise.resolve()
      if (balanceInFlight) return balanceInFlight
      balanceInFlight = (async () => {
        let account = null
        try {
          account = typeof ctx.get === 'function' ? ctx.get('deepseekAccount') : null
        } catch {
          account = null
        }
        if (!account || typeof account.getBalance !== 'function') {
          setFailure('no_service', '当前 DSH 未提供账号余额服务，请确认已启用 DeepSeek 账号插件。')
          return
        }
        try {
          if (typeof account.getState === 'function') {
            const view = await Promise.resolve(account.getState())
            if (view && view.links) {
              if (typeof view.links.usageUrl === 'string') usageUrl = view.links.usageUrl
              if (typeof view.links.topUpUrl === 'string') topUpUrl = view.links.topUpUrl
            }
          }
        } catch {}

        let result
        try {
          result = await account.getBalance({
            version: String(process.env.DSH_CLIENT_VERSION || process.env.DSH_VERSION || '') || 'unknown',
            locale: String(process.env.DSH_LOCALE || 'zh_CN'),
            timezoneOffsetSeconds: -new Date().getTimezoneOffset() * 60,
          })
        } catch (error) {
          if (!disposed) setFailure('error', `余额查询失败：${String(error?.message || error).slice(0, 120)}`)
          return
        }
        if (disposed) return
        if (!result) {
          setFailure('login_required', '尚未登录 DeepSeek 账号，请在「设置 → 账号与余额」登录。')
          return
        }
        if (result.status !== 'ready') {
          setFailure('error', '余额接口暂未就绪，稍后会自动重试。')
          return
        }

        const groups = new Map()
        const collect = (list, kind) => {
          if (!Array.isArray(list)) return
          for (const wallet of list) {
            if (!wallet) continue
            const amount = Number(wallet.balance)
            if (!Number.isFinite(amount)) continue
            const currency = String(wallet.currency || 'CNY').toUpperCase()
            let group = groups.get(currency)
            if (!group) {
              group = { normal: 0, bonus: 0, total: 0 }
              groups.set(currency, group)
            }
            group[kind] += amount
            group.total += amount
          }
        }
        collect(result.value, 'normal')
        collect(result.bonusWallets, 'bonus')
        if (groups.size === 0) {
          setFailure('error', '账号没有可用的余额钱包。')
          return
        }
        const currencies = [...groups.keys()]
        const currency = currencies.includes('CNY') ? 'CNY' : currencies[0]
        const group = groups.get(currency)
        const total = round6(group.total)
        lastBalance = total
        lastCurrency = currency
        lastRecharge = round6(group.normal)
        lastBonus = round6(group.bonus)
        lastBalanceAt = Date.now()
        observeBalance(total, currency)
        status = 'ok'
        message = ''
        logHost(`balance refreshed (${reason})`)
        publishState()
      })().catch((error) => {
        if (!disposed) setFailure('error', `余额刷新异常：${String(error?.message || error).slice(0, 120)}`)
      }).finally(() => {
        balanceInFlight = null
      })
      return balanceInFlight
    }

    function checkRefreshRequest() {
      try {
        if (!fs.existsSync(refreshFile)) return
        fs.rmSync(refreshFile, { force: true })
        refreshBalance('manual')
      } catch (error) {
        logHost(`refresh request failed: ${String(error?.message || error)}`)
      }
    }

    function launchTray() {
      if (!fs.existsSync(exePath)) {
        status = 'error'
        message = '托盘程序缺失，请重新编译 bin/dsh-tray-meter.exe。'
        logHost(`tray executable missing: ${exePath}`)
        return
      }
      try {
        try { fs.rmSync(stopFile, { force: true }) } catch {}
        try { fs.rmSync(path.join(stateDir, 'show.request'), { force: true }) } catch {}
        // Windows blocks or mis-resolves some launches directly from a non-ASCII
        // workspace path (E:\工作). Run a content-addressed copy under DSH_HOME,
        // whose path is ASCII on supported Windows profiles.
        const digest = createHash('sha256').update(fs.readFileSync(exePath)).digest('hex').slice(0, 12)
        const runtimeExe = path.join(stateDir, `dsh-tray-meter-${digest}.exe`)
        if (!fs.existsSync(runtimeExe)) {
          const tmpExe = `${runtimeExe}.tmp-${process.pid}`
          fs.copyFileSync(exePath, tmpExe)
          fs.renameSync(tmpExe, runtimeExe)
        }
        try {
          const keep = path.basename(runtimeExe)
          for (const name of fs.readdirSync(stateDir)) {
            if (/^dsh-tray-meter-[0-9a-f]{12}\.exe$/.test(name) && name !== keep) {
              try { fs.rmSync(path.join(stateDir, name), { force: true }) } catch {}
            }
          }
        } catch {}
        child = spawn(runtimeExe, ['--state', stateFile, '--parent-pid', String(process.pid)], {
          cwd: stateDir,
          stdio: 'ignore',
          windowsHide: true,
        })
        logHost(`tray helper spawned pid=${child.pid || 'unknown'} exe=${path.basename(runtimeExe)}`)
        child.on('error', (error) => logHost(`tray helper failed to start: ${String(error?.message || error)}`))
        child.on('exit', (code, signal) => {
          logHost(`tray helper exited code=${String(code)} signal=${String(signal)}`)
          child = null
        })
      } catch (error) {
        logHost(`tray executable could not be spawned: ${String(error?.message || error)}`)
      }
    }

    try {
      disposers.push(ctx.on('session/event', onSessionEvent))
    } catch (error) {
      logHost(`session/event subscription failed: ${String(error?.message || error)}`)
    }

    scanLiveSessions()
    publishState()
    launchTray()
    refreshBalance('startup')

    timers.push(setInterval(() => refreshBalance('timer'), BALANCE_POLL_MS))
    timers.push(setInterval(checkRefreshRequest, REFRESH_WATCH_MS))
    timers.push(setInterval(publishState, HEARTBEAT_MS))

    return () => {
      disposed = true
      for (const timer of timers) {
        try { clearInterval(timer) } catch {}
      }
      for (const dispose of disposers) {
        try { dispose() } catch {}
      }
      try { fs.writeFileSync(stopFile, String(Date.now()), 'utf8') } catch {}
      if (child) {
        try { if (typeof child.kill === 'function') child.kill() } catch {}
      }
    }
  })
}
