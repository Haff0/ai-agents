import type { Register, ThemeSetArgs } from 'claude-code'

import { makeColors } from './make-colors.js'
import { SCENE } from './scene'

const { theme, problems } = makeColors({
  label: 'Night beach',
  roles: { accent: '#3aa6c9', danger: '#c0413b', success: '#3f8a6a', warning: '#a87414', pro: '#7a5bb0' },
  dark: {
    gray: {
      anchors: {
        'surface-0': '#07111f',
        'surface-1': '#0c1a2c',
        'surface-2': '#112238',
        'surface-3': '#172a43',
        'text-primary': '#eaf3fb',
        'text-secondary': '#c2d4e8',
        'text-muted': '#9fb4cd',
      },
    },
  },
})

const LOOK: ThemeSetArgs = {
  colors: theme,
  overrideColorScheme: 'dark',
  backdrop: { scene: 'night-beach' },
}

export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    const unpainted = problems.find(line => line.startsWith("Desktop won't paint"))

    if (unpainted !== undefined) {
      $.ui.toast(unpainted)
    }
    const set = await $.theme.set(LOOK)

    if (!set.isDrawn) {
      $.ui.status(set.reason)
    }

    return next(e)
  })

  on('ui.render', { component: 'Backdrop' }, ($, e, next) => {
    if (e.surface !== 'desktop' && e.surface !== 'mobile') {
      return next(e)
    }
    const { Svg } = $.ui.resolve(e)

    return <Svg source={SCENE} alt="A night beer party on the beach, with friends bathing in the sea" isInteractive />
  })
}
