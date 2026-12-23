import type { On } from 'claude-code'
import { expect, mock, test } from 'claude-code/testing'

const SCROLL = { offset: 0, bodyRows: 10 }
const PROPS = { hasSurvey: false, isCollapsed: false, isWorking: false, maxRows: 10, bodyColumns: 110, scroll: SCROLL, view: {} }
const BAND = { plugin: 'freefall', component: 'AbovePrompt', props: PROPS } as const
const row = (plugin: string, text: string) => ({ plugin, tree: { type: 'Text', props: {}, children: [text] } })

/** Stands in for the PC: the app installed or not, and what it prints. */
function pc(on: On, has: { app?: string; says?: string[]; answer?: string }) {
  const ran: string[][] = []
  const toasts: string[] = []
  let app = has.app
  on('env.get', (_, e) => ({ value: { LOCALAPPDATA: 'C:\\L', OS: 'Windows_NT' }[e.name as string] }))
  on('fs.exists', () => ({ value: app !== undefined }))
  on('fs.read', (_, e) => ({ value: String(e.path).endsWith('version.txt') ? `${app ?? ''}\n` : '{"version":"0.1.0"}' }))
  on('tool.call', { tool: 'AskUserQuestion' }, (_, e) => ({ result: { questions: e.questions, answers: { [e.questions[0]!.question]: has.answer ?? 'Not now' } } }))
  mock.clock(on)
  on('ui.toast', (_, e) => { toasts.push(String(e.text)); return { value: undefined } })
  on('process.run', (_, e) => {
    ran.push([...e.argv])
    if (e.argv[0] === 'powershell.exe') app = '0.1.0'
    return { value: { exitCode: 0, stdout: '', stderr: '', isStdoutTruncated: false, isStderrTruncated: false } }
  })
  on('process.spawn', async function* () {
    // In uneven pieces, as a pipe gives them.
    const all = (has.says ?? []).map(s => `${s}\n`).join('')
    for (let i = 0; i < all.length; i += 17) yield { stream: 'stdout' as const, text: all.slice(i, i + 17) }
    await new Promise(() => {})
    return { value: { code: 0, signal: null } }
  })
  on('command.register', () => ({ value: { command: 'freefall' } }))
  on('session.start', (_, e) => ({ cwd: e.cwd }))
  return { ran, toasts }
}
const START = { cwd: '/', surface: 'terminal', isInteractive: true } as const

test('the button opens the app', async ($, on) => {
  const { ran } = pc(on, { app: '0.1.0' })
  const ui = await $.ui.mount({ ...BAND, surface: 'terminal' })
  await ui.press({ key: 'freefall' })
  expect(ran.length).toBe(1)
  expect(ran[0]!.slice(0, 2)).toEqual(['C:\\L\\FreeFall\\app\\FreeFall.exe', 'open'])
  await ui.unmount()
})

test('it asks before downloading, and takes no for an answer', async ($, on) => {
  const { ran } = pc(on, { answer: 'Not now' })
  const ui = await $.ui.mount({ ...BAND, surface: 'terminal' })
  await ui.press({ key: 'freefall' })
  expect(ran.length).toBe(0)
  await ui.unmount()
})

test('after a yes it installs, then opens', async ($, on) => {
  const { ran } = pc(on, { answer: 'Download' })
  const ui = await $.ui.mount({ ...BAND, surface: 'terminal' })
  await ui.press({ key: 'freefall' })
  expect(ran.map(r => r[0]!.split('\\').pop())).toEqual(['powershell.exe', 'FreeFall.exe'])
  await ui.unmount()
})

test('it shows the step under way and a Stop button', async ($, on) => {
  const { ran } = pc(on, { app: '0.1.0', says: ['{"state":"ready","step":"","mic":false}', '{"state":"working","step":"Typing the name","mic":false}'] })
  await $.session.start(START)
  const ui = await $.ui.mount({ ...BAND, surface: 'terminal' })
  expect(await ui.find({ type: 'Text', text: /Typing the name/ })).toBeDefined()
  await ui.press({ key: 'freefall-stop' })
  expect(ran[0]![1]).toBe('stop')
  await ui.unmount()
})

test('work handed back waits in the prompt box', async ($, on) => {
  pc(on, { app: '0.1.0', says: ['{"prompt":"Fix the failing login test"}'] })
  const filled: string[] = []
  on('prompt.read', () => ({ value: { text: '', cursor: 0 } }))
  on('prompt.fill', (_, e) => { filled.push(`${e.mode}:${e.text}`); return { isFilled: true } })
  await $.session.start(START)
  const ui = await $.ui.mount({ ...BAND, surface: 'terminal' })
  for (let i = 0; i < 50 && filled.length === 0; i++) await ui.redraw()
  await ui.unmount()
  expect(filled).toEqual(['replace:Fix the failing login test'])
})

test('it shares a line with another mod', async ($, on) => {
  pc(on, { app: '0.1.0' })
  on('ui.render', { component: 'AbovePromptList' }, ($, e) => {
    const { Text } = $.ui.resolve(e)
    return <Text>rows:{e.props.rows.map(r => r.plugin).join(',')}</Text>
  })
  const rows = [row('prompt-master', 'Prompt Master'), row('freefall', 'FreeFall')]
  const ui = await $.ui.mount({ plugin: 'freefall', component: 'AbovePromptList', props: { ...PROPS, rows }, surface: 'terminal' } as never)
  expect((await ui.find({ type: 'Text', text: /rows:/ }))?.text).toBe('rows:prompt-master')
  expect(await ui.find({ type: 'Button', key: 'freefall' })).toBeDefined()
  await ui.unmount()
})

test('/freefall passes a request on', async ($, on) => {
  const { ran } = pc(on, { app: '0.1.0' })
  await $.command.run({ command: 'freefall', args: 'open my downloads folder' } as never)
  expect(ran[0]!.slice(1, 3)).toEqual(['say', 'open my downloads folder'])
})
