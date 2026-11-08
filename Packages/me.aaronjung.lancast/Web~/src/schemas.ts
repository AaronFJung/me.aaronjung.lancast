import { z } from 'zod'

// What the headset says over the control data channel. ControlMessage in Runtime/Viewers.cs sends it.
export const HeadsetStateSchema = z.enum(['live', 'switching', 'paused', 'stopped'])
export type HeadsetState = z.infer<typeof HeadsetStateSchema>

// The names ControlIcon in Runtime/LanCastTypes.cs sends.
export const ControlIconSchema = z.enum(['none', 'reset', 'home', 'play', 'pause', 'next', 'back', 'check', 'up', 'headset', 'retry'])
export type ControlIcon = z.infer<typeof ControlIconSchema>

// One control in a menu: a button, select, toggle or submenu. A toggle's value is 0 (off) or 1 (on). An icon we don't know gets none.
// A select has its choices and a style (a tap cycles to the next, or opens a list). Its picked option comes in value, and later in "value" messages.
// A submenu has the id of the menu it opens in target.
export const ControlButtonSchema = z.object({
	id: z.number().int(),
	label: z.string(),
	icon: ControlIconSchema.catch('none'),
	kind: z.enum(['button', 'select', 'toggle', 'submenu']).catch('button'),
	style: z.enum(['cycle', 'list']).catch('cycle'),
	options: z.array(z.string()).catch([]),
	value: z.number().int().catch(0),
	target: z.number().int().catch(0),
})
export type ControlButton = z.infer<typeof ControlButtonSchema>

// One page of the drawer: the title a Back row to it uses, and its controls. Menu 0 is the top level, a submenu row opens one by its id.
export type ControlMenu = { id: number; title: string; items: ControlButton[] }

const ControlMenuSchema = z.object({
	id: z.number().int(),
	title: z.string().catch(''),
	// A bad control is dropped, the rest still show. So is a select with nothing to pick.
	items: z.array(z.unknown()).transform((list) => list.flatMap((item) => {
		const parsed = ControlButtonSchema.safeParse(item)
		return parsed.success && (parsed.data.kind !== 'select' || parsed.data.options.length > 0) ? [parsed.data] : []
	})),
})

export const ControlMessageSchema = z.discriminatedUnion('type', [
	z.object({ type: z.literal('state'), state: HeadsetStateSchema }),
	// The epoch goes up with every scene that binds. A headset from before it was added leaves it out.
	z.object({ type: z.literal('cameras'), count: z.number().int(), epoch: z.number().int().optional() }),
	z.object({
		type: z.literal('controls'),
		// Which build of the menus. Presses and picks send it back, so the headset can ignore ids from an older build.
		version: z.number().int().catch(0),
		// A bad menu is dropped, the rest still show.
		menus: z.array(z.unknown()).transform((list) => list.flatMap((menu) => {
			const parsed = ControlMenuSchema.safeParse(menu)
			return parsed.success ? [parsed.data] : []
		})),
	}),
	// A select or toggle changed, from any page or from the app.
	z.object({ type: z.literal('value'), id: z.number().int(), value: z.number().int() }),
])
export type ControlMessage = z.infer<typeof ControlMessageSchema>

// What the headset says about itself at /lancast/settings.
export const HeadsetSettingsSchema = z.object({
	pairing: z.boolean().catch(false),
	maxCameras: z.unknown().transform((value) => Math.max(1, Number(value) || 1)),
	introName: z.string().catch(''),
	introImage: z.boolean().catch(false),
})
export type HeadsetSettings = z.infer<typeof HeadsetSettingsSchema>
