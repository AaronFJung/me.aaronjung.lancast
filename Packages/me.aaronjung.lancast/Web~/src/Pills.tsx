import { createElement, useEffect, useState } from 'react'
import { Icon } from './Icon'
import { CONTROL_ICONS, SELECT_SLIDE_MS } from './constants'
import type { ControlButton } from './schemas'

// Every control in the drawer is a pill on one line. The controls are dark. Submenus and Back are gray:
// they only move around the menus, nothing happens on the headset.

const clampIndex = (value: number, options: string[]) => Math.min(Math.max(0, value), options.length - 1)

type Slide = { index: number; leaving: number | null; dir: 'next' | 'prev'; tick: number }

// The value of a select. When it changes the old one slides out and the new one flies in, from the right when it's the next option
// and from the left when it's an earlier one. All options sit invisible in the same spot, so the box is as wide as the longest.
function SlidingValue({ options, index, wraps }: { options: string[]; index: number; wraps: boolean }) {
	const [slide, setSlide] = useState<Slide>({ index, leaving: null, dir: 'next', tick: 0 })

	// Derived while rendering, so the new value never shows for a frame without its animation.
	if (slide.index !== index) {
		setSlide({ index, leaving: slide.index, dir: wraps || index > slide.index ? 'next' : 'prev', tick: slide.tick + 1 })
	}

	useEffect(() => {
		if (slide.leaving === null) return
		const timer = window.setTimeout(() => setSlide((s) => ({ ...s, leaving: null })), SELECT_SLIDE_MS)
		return () => clearTimeout(timer)
	}, [slide.tick, slide.leaving])

	return (
		<span className="value-box">
			{options.map((option, i) => <span key={i} className="sizer" aria-hidden>{option}</span>)}
			{slide.leaving !== null && <span key={`out-${slide.tick}`} className={`value out ${slide.dir}`}>{options[slide.leaving]}</span>}
			<span key={`in-${slide.tick}`} className={slide.tick > 0 ? `value in ${slide.dir}` : 'value'}>{options[index]}</span>
		</span>
	)
}

// A pill that blurs itself after a click, so the keyboard shortcuts keep working.
function Pill({ secondary, disabled, onClick, children, ...rest }: {
	secondary?: boolean
	disabled: boolean
	onClick: () => void
	children: React.ReactNode
} & React.AriaAttributes & { role?: string }) {
	return (
		<button
			{...rest}
			type="button"
			className={secondary ? 'pill secondary' : 'pill'}
			disabled={disabled}
			onClick={(e) => {
				e.currentTarget.blur()
				onClick()
			}}
		>
			{children}
		</button>
	)
}

// Runs on the headset when pressed. The label, then its icon if it has one.
export function ButtonPill({ control, disabled, onPress }: { control: ControlButton; disabled: boolean; onPress: () => void }) {
	return (
		<Pill disabled={disabled} onClick={onPress}>
			<span>{control.label}</span>
			{control.icon !== 'none' && createElement(CONTROL_ICONS[control.icon])}
		</Pill>
	)
}

// The label and the value. A cycle select goes to the next option when tapped (and wraps), a list select asks the page to open its panel.
export function SelectPill({ control, value, disabled, onPick, onOpenList }: {
	control: ControlButton
	value: number
	disabled: boolean
	onPick: (index: number) => void
	onOpenList: () => void
}) {
	const index = clampIndex(value, control.options)
	const list = control.style === 'list'

	return (
		<Pill disabled={disabled} onClick={() => (list ? onOpenList() : onPick((index + 1) % control.options.length))}>
			<span>{control.label}</span>
			<SlidingValue options={control.options} index={index} wraps={!list} />
		</Pill>
	)
}

// The label and a switch. A tap flips it, the thumb slides across.
export function TogglePill({ control, on, disabled, onToggle }: {
	control: ControlButton
	on: boolean
	disabled: boolean
	onToggle: (on: boolean) => void
}) {
	return (
		<Pill role="switch" aria-checked={on} disabled={disabled} onClick={() => onToggle(!on)}>
			<span>{control.label}</span>
			<span className={on ? 'switch on' : 'switch'}><span className="thumb" /></span>
		</Pill>
	)
}

// Opens another menu: the label and an arrow. Nothing is sent to the headset, it's this page's own browsing.
export function SubmenuPill({ control, disabled, onOpen }: { control: ControlButton; disabled: boolean; onOpen: () => void }) {
	return (
		<Pill secondary disabled={disabled} onClick={onOpen}>
			<span>{control.label}</span>
			<Icon name="next" className="chevron" />
		</Pill>
	)
}

// First in a submenu. Goes back one menu, and says which: Back to the menu before this one.
export function BackPill({ title, disabled, onBack }: { title: string; disabled: boolean; onBack: () => void }) {
	return (
		<Pill secondary disabled={disabled} onClick={onBack}>
			<Icon name="back" className="chevron" />
			<span>{title ? `Back to ${title}` : 'Back'}</span>
		</Pill>
	)
}

// Title on top, the options below, the picked one marked. Picking one applies it and closes. So does a click outside, or Escape.
export function SelectModal({ control, value, onPick, onClose }: {
	control: ControlButton
	value: number
	onPick: (index: number) => void
	onClose: () => void
}) {
	useEffect(() => {
		const onKey = (e: KeyboardEvent) => {
			if (e.key === 'Escape') onClose()
		}
		window.addEventListener('keydown', onKey)
		return () => window.removeEventListener('keydown', onKey)
	}, [onClose])

	const index = clampIndex(value, control.options)

	return (
		<div id="modal" onClick={onClose}>
			<div className="panel" role="dialog" aria-modal="true" aria-label={control.label} onClick={(e) => e.stopPropagation()}>
				<div className="title">{control.label}</div>
				<div className="options">
					{control.options.map((option, i) => (
						<button
							key={i}
							type="button"
							className={i === index ? 'picked' : ''}
							onClick={() => {
								onPick(i)
								onClose()
							}}
						>
							<span>{option}</span>
							{i === index && <Icon name="check" />}
						</button>
					))}
				</div>
			</div>
		</div>
	)
}
