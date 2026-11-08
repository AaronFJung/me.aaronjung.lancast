import { createElement } from 'react'
import { CONTROL_ICONS } from './constants'
import type { ControlIcon } from './schemas'

// One of the icons in CONTROL_ICONS, by name.
export const Icon = ({ name, className }: { name: Exclude<ControlIcon, 'none'>; className?: string }) => createElement(CONTROL_ICONS[name], { className })
