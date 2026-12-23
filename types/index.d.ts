/** What the FreeFall app last said it was doing. */
export type FreeFallView = {
  state: 'off' | 'ready' | 'working' | 'watching' | 'paused' | 'asking' | 'problem' | 'installing'
  step: string
  mic: boolean
}

declare module 'claude-code' {
  interface PluginState {
    freefall: { view: FreeFallView }
  }
}
