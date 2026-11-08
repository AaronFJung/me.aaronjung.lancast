import type { IconType } from 'react-icons'
import { LuCheck, LuChevronLeft, LuChevronRight, LuChevronUp, LuClock, LuGlasses, LuHouse, LuPause, LuPlay, LuPower, LuRefreshCw, LuRotateCcw, LuX } from 'react-icons/lu'
import type { ControlIcon } from './schemas'

// The mouse this close to the bottom edge opens the drawer, and it closes a moment after the mouse leaves it.
export const DRAWER_EDGE_PX = 64 * 2
export const DRAWER_CLOSE_MS = 3000

// After a press the buttons rest for a moment, so a double click can't run the action twice.
export const PRESS_COOLDOWN_MS = 500

// How long the row of buttons takes to fade out or in when the headset changes them. Matches the transition in App.css.
export const CONTROLS_FADE_MS = 100

// How long the camera grid takes to fade out when the scene changes. Matches the transition in App.css. It fades back in on the next new frame.
export const GRID_FADE_MS = 100
// The most it waits for that frame before fading in anyway.
export const FRAME_WAIT_MAX_MS = 1500

// How long a select's value takes to slide out and the next one in. Matches the animations in App.css.
export const SELECT_SLIDE_MS = 250

// The headset answers a pick within milliseconds. One it hasn't answered by then it ignored (it was between scenes), so stop waiting.
export const PICK_ANSWER_MS = 1000

export const GATHER_TIMEOUT_MS = 3000
export const RETRY_MS = 2000
// Another viewer is being asked right now, try again after they're done.
export const BUSY_RETRY_MS = 5000

// The stats tick runs once a second. This many ticks in a row without a new decoded frame means the stream stalled.
// The headset can't always tell us it's paused (Quest suspends the app when it comes off, the connection stays up), so we notice from here.
export const STALL_AFTER_TICKS = 3

// The headset gives us this after it approves us, we send it back so a reconnect doesn't ask again.
export const TOKEN_HEADER = 'X-LanCast-Token'
export const TOKEN_KEY = 'lancast.token'

// The 6 digits we show here and the headset shows in its popup, so the person can check it's their browser.
export const CODE_HEADER = 'X-LanCast-Code'

// A blank page shows until this long has passed, then the loading text.
export const LOADING_TEXT_DELAY_MS = 700

// The intro ends on its animation. This is only in case that never fires.
export const INTRO_FALLBACK_MS = 4000

// How long to wait for the intro image to decode before showing the intro anyway.
export const IMAGE_PRELOAD_TIMEOUT_MS = 1500

// What the overlay says when there's nothing to watch, by why: a Pairing phase or a HeadsetState.
export const MESSAGES = {
	denied: { text: 'Connection denied', icon: LuX },
	timeout: { text: 'Connection timed out', icon: LuClock },
	stopped: { text: 'Casting was turned off', icon: LuPower },
	paused: { text: 'Headset paused', icon: LuPause },
} satisfies Record<string, { text: string; icon: IconType }>

// Every icon the page draws, by name: the ones a scene can pick for a button, and the ones the page's own interface uses.
// The names are ControlIcon in Runtime/LanCastTypes.cs. "none" has no icon.
export const CONTROL_ICONS: Record<Exclude<ControlIcon, 'none'>, IconType> = {
	reset: LuRotateCcw,
	home: LuHouse,
	play: LuPlay,
	pause: LuPause,
	next: LuChevronRight, // a row that goes somewhere: a submenu, a select
	back: LuChevronLeft, // a row that goes back a menu
	check: LuCheck, // the option that is picked in a list
	up: LuChevronUp, // the drawer's handle
	headset: LuGlasses, // approve in the headset
	retry: LuRefreshCw, // try the connection again
}
