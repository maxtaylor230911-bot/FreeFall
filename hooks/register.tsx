import { atom, read, update } from 'claude-code'
import type { EngineInterface, Register, RenderElement } from 'claude-code'

import type { FreeFallView } from '../types'

const OFF: FreeFallView = { state: 'off', step: '', mic: false }
const view = atom({ plugin: 'freefall', key: 'view' } as const, OFF)

// Tells the app which terminal to hand work back to.
const client = crypto.randomUUID()

const home = async ($: EngineInterface) => `${(await $.env.get('LOCALAPPDATA')) ?? ''}\\FreeFall\\app`
const exe = async ($: EngineInterface) => `${await home($)}\\FreeFall.exe`

async function version($: EngineInterface) {
  const manifest = JSON.parse(await $.fs.read(`${$.plugin.root}/.claude-plugin/plugin.json`))
  return String(manifest.version)
}

/** Downloads the app after asking. Resolves false when it is not there to use. */
async function ready($: EngineInterface): Promise<boolean> {
  if ((await $.env.get('OS')) !== 'Windows_NT') {
    $.ui.toast('FreeFall works on Windows only.')
    return false
  }
  if ((await read($, view)).state === 'installing') return false
  const has = await $.fs.exists(await exe($))
  const wanted = await version($)
  const have = has ? (await $.fs.read(`${await home($)}\\version.txt`).catch(() => '')).trim() : ''
  if (has && have === wanted) return true

  const yes = has ? 'Update' : 'Download'
  const answer = await $.ui
    .ask(has ? `Update FreeFall from ${have || 'an older version'} to ${wanted}?` : 'FreeFall needs its Windows app (about 80 MB, from its GitHub releases). Download it?', {
      header: 'FreeFall',
      options: [yes, 'Not now'],
    })
    .catch(() => 'Not now')
  if (answer !== yes) return has
  const was = await read($, view)
  await update($, view, (): FreeFallView => ({ ...OFF, state: 'installing' }))
  try {
    const got = await $.process.run(
      ['powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', `${$.plugin.root}\\install.ps1`, '-Version', wanted],
      { timeoutMs: 600_000 },
    )
    if (got.exitCode === 0) return true
    $.ui.toast(`FreeFall was not installed: ${(got.stderr || got.stdout).trim().split('\n')[0]?.slice(0, 160) ?? 'unknown problem'}`)
    return has
  } catch {
    $.ui.toast('FreeFall was not installed: the download took too long.')
    return has
  } finally {
    await update($, view, () => was)
  }
}

async function send($: EngineInterface, ...args: string[]) {
  if (!(await ready($))) return false
  try {
    const got = await $.process.run([await exe($), ...args, '--client', client], { timeoutMs: 30_000 })
    if (got.exitCode === 0) return true
  } catch {
    // told below
  }
  $.ui.toast('FreeFall did not start. Try again, or open it from the Start menu.')
  return false
}

/** Follows the app for as long as the session lasts. */
async function follow($: EngineInterface) {
  for (;;) {
    if (await $.fs.exists(await exe($)).catch(() => false)) {
      try {
        let rest = ''
        for await (const { stream, text } of $.process.spawn({ argv: [await exe($), 'follow', '--client', client] })) {
          if (stream !== 'stdout') continue
          const lines = (rest + text).split('\n')
          rest = lines.pop() ?? ''
          for (const line of lines) await take($, line)
        }
      } catch {
        // the app is being replaced: look again shortly
      }
      if ((await read($, view)).state !== 'installing') await update($, view, () => OFF)
    }
    await $.clock.sleep(4000)
  }
}

async function take($: EngineInterface, line: string) {
  let said: { state?: FreeFallView['state']; step?: string; mic?: boolean; prompt?: string }
  try {
    said = JSON.parse(line)
  } catch {
    return
  }
  if (typeof said.prompt === 'string') {
    // Never sent by itself: it waits in the box for the person to read.
    const draft = (await $.prompt.read()).text
    const { isFilled } = await $.prompt.fill({ text: draft.trim() ? `\n\n${said.prompt}` : said.prompt, mode: draft.trim() ? 'append' : 'replace' })
    $.ui.toast(isFilled ? 'FreeFall wrote a prompt for you. Read it, then press Enter.' : 'FreeFall had a prompt for you, but the prompt box was busy.')
    return
  }
  const { state } = said
  if (!state) return
  await update($, view, (): FreeFallView => ({ state, step: said.step ?? '', mic: said.mic === true }))
}

/** The button, with what the app is doing beside it. */
async function button($: EngineInterface, e: Parameters<EngineInterface['ui']['resolve']>[0], room: number): Promise<RenderElement> {
  const { Box, Button, Text } = $.ui.resolve(e)
  const now = await read($, view)
  const isBusy = now.state === 'working' || now.state === 'paused'
  const words = {
    off: '', ready: now.mic ? 'listening' : '', watching: 'watching', installing: 'installing...', problem: 'needs a look',
    asking: 'needs your answer', paused: 'paused while you use the mouse', working: now.step || 'working',
  }[now.state]
  const shown = words.length > room ? `${words.slice(0, Math.max(0, room - 3)).trimEnd()}...` : words
  return (
    <Box gap={1}>
      <Button key="freefall" label="FreeFall" onPress={() => void send($, 'open')} />
      {isBusy && <Button key="freefall-stop" label="Stop" onPress={() => void send($, 'stop')} />}
      {shown.length > 3 && (now.state === 'asking' ? <Text color="warning" wrap="truncate">{shown}</Text> : <Text dimColor wrap="truncate">{shown}</Text>)}
    </Box>
  )
}

export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    await $.command.register({ name: 'freefall', description: 'Control this PC by voice or text. Add a request to start it at once, or stop, or settings.' })
    if (e.isInteractive) void follow($).catch(() => undefined) // ends when the mod is unloaded
    return next(e)
  })

  on('command.run', { command: 'freefall' }, async ($, e) => {
    const args = e.args.trim()
    const verb = args.toLowerCase()
    if (verb === 'stop') return { text: (await send($, 'stop')) ? 'FreeFall stopped.' : 'FreeFall is not available.' }
    if (verb === 'settings') return { text: (await send($, 'settings')) ? 'FreeFall settings opened.' : 'FreeFall is not available.' }
    if (args) return { text: (await send($, 'say', args)) ? 'FreeFall is on it.' : 'FreeFall is not available.' }
    return { text: (await send($, 'open')) ? 'FreeFall opened.' : 'FreeFall is not available.' }
  })

  on('ui.render', { component: 'AbovePrompt' }, async ($, e, next) => {
    if (e.props.hasSurvey) return next(e)
    return button($, e, e.props.bodyColumns - 24)
  })

  // Each mod gets its own line. When another mod has one, sit beside it instead of taking a second line.
  on('ui.render', { component: 'AbovePromptList' }, async ($, e, next) => {
    const others = e.props.rows.filter(row => row.plugin !== 'freefall')
    if (e.props.hasSurvey || others.length === 0 || others.length === e.props.rows.length || e.props.bodyColumns < 60) return next(e)
    const { Box } = $.ui.resolve(e)
    const rest = await next({ ...e, props: { ...e.props, rows: others } })
    return (
      <Box gap={1}>
        <Box flexShrink={0}>{rest}</Box>
        {await button($, e, e.props.bodyColumns - 52)}
      </Box>
    )
  })
}
