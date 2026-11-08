import { createElement, useEffect, useRef, useState } from 'react';
import { Icon } from './Icon';
import './App.css';
import { BackPill, ButtonPill, SelectModal, SelectPill, SubmenuPill, TogglePill } from './Pills';
import { BUSY_RETRY_MS, CODE_HEADER, CONTROLS_FADE_MS, DRAWER_CLOSE_MS, DRAWER_EDGE_PX, FRAME_WAIT_MAX_MS, GATHER_TIMEOUT_MS, GRID_FADE_MS,IMAGE_PRELOAD_TIMEOUT_MS, INTRO_FALLBACK_MS, LOADING_TEXT_DELAY_MS, MESSAGES, PICK_ANSWER_MS, PRESS_COOLDOWN_MS, RETRY_MS, STALL_AFTER_TICKS, TOKEN_HEADER, TOKEN_KEY } from './constants';
import { ControlMessageSchema, HeadsetSettingsSchema, type ControlButton, type ControlMenu, type ControlMessage, type HeadsetSettings, type HeadsetState } from './schemas';

function parseControlMessage(data: unknown): ControlMessage | null {
	if (typeof data !== 'string') return null

	try {
		const parsed = ControlMessageSchema.safeParse(JSON.parse(data))
		return parsed.success ? parsed.data : null
	} catch {
		// Not JSON.
		return null
	}
}

// The page opens it, the headset answers on it. Presses go back the same way, see App's press().
function openControlChannel(pc: RTCPeerConnection, onMessage: (message: ControlMessage) => void): RTCDataChannel {
	const channel = pc.createDataChannel('lancast');
	channel.onmessage = (e) => {
		const message = parseControlMessage(e.data);
		if (message) onMessage(message);
	}
	return channel;
}

// Where we are in asking the headset's user for approval.
type Pairing =
	| { phase: 'none' }
	| { phase: 'waiting', code: string }
	| { phase: 'denied' }
	| { phase: 'timeout' };

type State = {
	pairing: Pairing;
	connected: boolean;
	// What the headset last told us over the control channel. Null until its first message arrives.
	headset: HeadsetState | null;
	stalled: boolean;
	// What the page is doing while it connects, shown on its own, fading in and out.
	note: string;
};

// What covers the videos. Nothing at all while casting is live.
type Overlay =
	| { kind: 'blank' }
	| { kind: 'loading', text: string }
	| { kind: 'code', code: string }
	| { kind: 'message', reason: keyof typeof MESSAGES };

function overlayFor(input: State): Overlay | null {
	switch (input.pairing.phase) {
		case 'waiting':
			return { kind: 'code', code: input.pairing.code };
		case 'denied':
		case 'timeout':
			return { kind: 'message', reason: input.pairing.phase };
	}

	// Whatever the overlay says, it covers everything: the videos and the drawer.
	if (!input.connected) return { kind: 'loading', text: input.note };

	switch (input.headset) {
		case 'stopped':
		case 'paused':
			return { kind: 'message', reason: input.headset };
		case 'switching':
			return { kind: 'loading', text: 'Switching scenes' };
	}

	if (input.stalled) return { kind: 'loading', text: 'Waiting for video' };

	return null;
}

// Who a control is, apart from its value. Ids are only places in the scene's list, so the next scene's first control has the same id
// as this one's: keyed by this instead, a new scene's control never takes over the old one's row and its animation.
const controlKey = (c: ControlButton) => `${c.id}:${c.kind}:${c.style}:${c.label}:${c.icon}:${c.target}:${c.options.join('\n')}`

// What the drawer's layout depends on. Not the value of a select or toggle: that changes without the whole drawer fading.
const controlsSignature = (menus: ControlMenu[]) => menus.map((m) => `${m.id}:${m.title}[${m.items.map(controlKey).join('|')}]`).join('#')

const withValue = (menus: ControlMenu[], id: number, value: number) => menus.map((m) => ({ ...m, items: m.items.map((c) => (c.id === id ? { ...c, value } : c)) }))

// What the headset's scene says about its cameras. The epoch goes up on every scene, so a scene with the same count still counts as new.
type Scene = { cameras: number; epoch: number }

// Resolves when each of these videos has shown a new frame, or after a while so a feed that never comes can't hold the page blank.
function waitForNewFrames(videos: (HTMLVideoElement | null)[], maxMs: number): Promise<void> {
	const frames = videos.map((video) => {
		if (!video || !('requestVideoFrameCallback' in video)) return Promise.resolve()
		return new Promise<void>((resolve) => video.requestVideoFrameCallback(() => resolve()))
	})
	return Promise.race([Promise.all(frames).then(() => {}), new Promise<void>((resolve) => setTimeout(resolve, maxMs))])
}

type VideoStats = { fps: number; width: number; height: number; kbps: number; jitter: number }
type Stats = { latency: number; videos: (VideoStats | null)[] }

// The branded intro, shown once each time the page opens.
type Intro = Pick<HeadsetSettings, 'introName' | 'introImage'>

// Holds the offer back until the intro is over, so the headset's popup and the page's code show up together.
let openIntroGate = () => {}
const introGate = new Promise<void>((resolve) => { openIntroGate = resolve })

// Decoded before the intro starts, so it doesn't pop in halfway through. Gives up after a moment.
async function preloadImage(src: string): Promise<void> {
	const image = new Image()
	image.src = src
	await Promise.race([image.decode().catch(() => {}), new Promise((resolve) => setTimeout(resolve, IMAGE_PRELOAD_TIMEOUT_MS))])
}

// localStorage throws in some private windows, the page still works without it.
function readToken(): string | null {
	try { return localStorage.getItem(TOKEN_KEY) } catch { return null }
}
function saveToken(token: string) {
	try { localStorage.setItem(TOKEN_KEY, token) } catch { /* nothing to do */ }
}

// Random, not a hash of anything: the code only has to be the same on both screens.
function newCode(): string {
	const [number] = crypto.getRandomValues(new Uint32Array(1))
	return String(number % 1_000_000).padStart(6, '0')
}

// The headset said no (or not yet) with this status. 403 denied, 408 nobody answered, 429 someone else is being asked.
class HeadsetError extends Error {
	status: number
	constructor(status: number, message: string) {
		super(message)
		this.status = status
	}
}

async function fetchSettings(): Promise<HeadsetSettings> {
	const res = await fetch('/lancast/settings')
	if (!res.ok) throw new Error(`Headset settings failed (${res.status})`)

	return HeadsetSettingsSchema.parse(await res.json())
}

// Resolves once ICE gathering finishes (every candidate is in the SDP), or after a timeout.
function waitForIceGathering(pc: RTCPeerConnection, timeoutMs: number): Promise<void> {
	if (pc.iceGatheringState === 'complete') return Promise.resolve()
	return new Promise((resolve) => {
		const done = () => {
			clearTimeout(timer)
			pc.removeEventListener('icegatheringstatechange', check)
			resolve()
		}
		const check = () => {
			if (pc.iceGatheringState === 'complete') done()
		}
		const timer = setTimeout(done, timeoutMs)
		pc.addEventListener('icegatheringstatechange', check)
	})
}

// Offers one recvonly H.264 video line per camera the headset allows, POSTs it, and applies the answer.
// The control channel has to be opened first, so the offer has it in.
// showCode is called just before the POST when the headset wants approval, its user is about to see the same code.
async function negotiate(
	pc: RTCPeerConnection,
	lines: number,
	code: string,
	showCode: (() => void) | null,
): Promise<void> {
	// getCapabilities lists codecs this browser can decode. Keep H.264 plus rtx (retransmissions).
	const caps = RTCRtpReceiver.getCapabilities('video')
	const codecs = caps ? caps.codecs.filter((c) => /^video\/(h264|rtx)$/i.test(c.mimeType)) : []

	for (let i = 0; i < lines; i++) {
		const transceiver = pc.addTransceiver('video', { direction: 'recvonly' })
		if (codecs.some((c) => /h264/i.test(c.mimeType))) transceiver.setCodecPreferences(codecs)

		// Chrome: play frames as soon as they decode instead of building a buffer. Ignored elsewhere.
		;(transceiver.receiver as RTCRtpReceiver & { jitterBufferTarget?: number }).jitterBufferTarget = 0
	}

	const offer = await pc.createOffer()
	await pc.setLocalDescription(offer)

	await waitForIceGathering(pc, GATHER_TIMEOUT_MS)

	const headers: Record<string, string> = { 'Content-Type': 'application/sdp', [CODE_HEADER]: code }
	const token = readToken()
	if (token) headers[TOKEN_HEADER] = token

	// Not before the intro is over, it's the headset's cue to show its popup.
	await introGate

	showCode?.()

	// With pairing on this waits for a human, so no timeout of our own. The headset gives up on its own.
	const res = await fetch('/lancast/offer', { method: 'POST', headers, body: pc.localDescription!.sdp })
	if (!res.ok) throw new HeadsetError(res.status, `Headset rejected offer (${res.status}): ${await res.text()}`)

	const newToken = res.headers.get(TOKEN_HEADER)
	if (newToken) saveToken(newToken)

	await pc.setRemoteDescription({ type: 'answer', sdp: await res.text() })
}

function App() {
	const videoRefs = useRef<(HTMLVideoElement | null)[]>([])
	const streams = useRef<MediaStream[]>([])
	const retryNow = useRef<() => void>(() => {})
	const channelRef = useRef<RTCDataChannel | null>(null)
	const drawerRef = useRef<HTMLDivElement>(null)
	const lineRef = useRef<HTMLDivElement>(null)
	const [status, setStatus] = useState<RTCPeerConnectionState>('connecting')
	const [error, setError] = useState<string | null>(null)
	const [stats, setStats] = useState<Stats | null>(null)
	const [showStats, setShowStats] = useState(false)
	const [stalled, setStalled] = useState(false)
	const [headset, setHeadset] = useState<HeadsetState | null>(null)
	// How many videos exist, from the headset's settings, and how many of them have a camera in them right now.
	const [lines, setLines] = useState(1)
	// The scene the headset is in, and the one the grid draws. They differ while a scene change fades: the grid fades out,
	// swaps while it can't be seen, and fades back in on the next new frame. Both are null until the headset's first message.
	const [scene, setScene] = useState<Scene | null>(null)
	const [shownScene, setShownScene] = useState<Scene | null>(null)
	const [gridFaded, setGridFaded] = useState(false)
	const cameras = shownScene?.cameras ?? 1
	// The buttons of the headset's current scene, and the ones the drawer draws. They differ for a moment when the buttons change:
	// the row fades out, swaps while it can't be seen, and fades back in.
	const [controls, setControls] = useState<ControlMenu[]>([])
	const [shown, setShown] = useState<ControlMenu[]>([])
	// The menus this viewer has opened, below the top level (menu 0), and which way the drawer last slid. Not shared: each page browses on its own.
	const [trail, setTrail] = useState<number[]>([])
	const [navDir, setNavDir] = useState<'next' | 'prev' | null>(null)
	const [fadedOut, setFadedOut] = useState(false)
	// The select whose list panel is open. Values live in the controls themselves, and the headset has the last word on them.
	const [listFor, setListFor] = useState<number | null>(null)
	// How many of this page's picks per control the headset hasn't answered yet. Only the answer to the last one is shown,
	// so tapping fast doesn't flick back through the older answers. The count runs out after PICK_ANSWER_MS without an answer.
	const pending = useRef<Record<number, { count: number; until: number }>>({})
	const unanswered = (id: number) => {
		const p = pending.current[id]
		return p && p.until > performance.now() ? p.count : 0
	}
	const listOpen = useRef(false)
	// The version of the latest menus from the headset. Sent with every press and pick.
	const menusVersion = useRef(0)
	// The drawer is open from the mouse or touch, or pinned open with the C key.
	const [drawer, setDrawer] = useState<'closed' | 'open' | 'pinned'>('closed')
	const [resting, setResting] = useState(false)
	const [pairing, setPairing] = useState<Pairing>({ phase: 'none' })
	const [intro, setIntro] = useState<Intro | null>(null)
	const introShown = useRef(false)
	// The page shows nothing but white until it knows whether there's an intro, and while the intro plays.
	const [booted, setBooted] = useState(false)
	const [waited, setWaited] = useState(false)
	// The words shown while connecting. One word for the whole connection, so it doesn't flicker through steps.
	const [note, setNote] = useState('Connecting')

	const finishIntro = () => {
		setIntro(null)
		setBooted(true)
		openIntroGate()
	}

	// A slow headset shouldn't leave a blank page, so after a moment the loading text shows.
	useEffect(() => {
		const timer = window.setTimeout(() => setWaited(true), LOADING_TEXT_DELAY_MS)
		return () => clearTimeout(timer)
	}, [])

	// The animation ending is what finishes the intro. This is only in case it never fires.
	useEffect(() => {
		if (!intro) return
		const timer = window.setTimeout(finishIntro, INTRO_FALLBACK_MS)
		return () => clearTimeout(timer)
	}, [intro])

	useEffect(() => {
		let pc: RTCPeerConnection | null = null
		let stopped = false
		let retryTimer: number | undefined
		let statsTimer: number | undefined

		const scheduleRetry = (ms = RETRY_MS) => {
			if (stopped) return
			clearTimeout(retryTimer)
			retryTimer = window.setTimeout(connect, ms)
		}

		const connect = async () => {
			pc?.close()
			clearInterval(statsTimer)
			clearTimeout(retryTimer)
			streams.current = []
			setStats(null)
			setStalled(false)
			setHeadset(null)
			setScene(null)
			setShownScene(null)
			setGridFaded(false)
			setControls([])
			pending.current = {}
			setListFor(null)
			setTrail([])
			setNavDir(null)
			setShown([])
			setFadedOut(false)
			channelRef.current = null
			setPairing({ phase: 'none' })
			setError(null)
			setStatus('connecting')
			setNote(introShown.current ? 'Reconnecting' : 'Connecting')

			const peer = new RTCPeerConnection({ iceServers: [] }) // LAN only
			pc = peer

			// The headset adds its tracks without a stream, so build one if streams is empty.
			// Which video line it came on decides which video it goes in.
			peer.ontrack = (e) => {
				const slot = peer.getTransceivers().indexOf(e.transceiver)
				const stream = e.streams[0] ?? new MediaStream([e.track])
				streams.current[slot] = stream

				const video = videoRefs.current[slot]
				if (video) video.srcObject = stream
			}

			peer.onconnectionstatechange = () => {
				if (pc !== peer) return // an older connection, ignore it
				setStatus(peer.connectionState)
				if (peer.connectionState === 'connected') setPairing({ phase: 'none' })
				if (peer.connectionState === 'failed') scheduleRetry()
			}

			// Once a second, for each video: resolution, fps, and bitrate from the bytes received since the last tick.
			const lastBytes = new Map<string, number>()
			const lastDecoded = new Map<string, number>()
			let lastTime = 0
			let rtt = 0
			let stalledTicks = 0
			statsTimer = window.setInterval(async () => {
				const report = await peer.getStats()
				const now = performance.now()
				const seconds = lastTime ? (now - lastTime) / 1000 : 0
				lastTime = now

				// A report names its video line by mid, the line's place in the transceiver list is the video's slot.
				const mids = peer.getTransceivers().map((t) => t.mid)
				const videos: (VideoStats | null)[] = Array(mids.length).fill(null)
				let moved = false

				report.forEach((s) => {
					if (s.type === 'candidate-pair' && s.state === 'succeeded' && s.currentRoundTripTime != null) {
						rtt = Math.round(s.currentRoundTripTime * 1000)
					}
					// Lines with no camera never get a packet, leave them out.
					if (s.type !== 'inbound-rtp' || s.kind !== 'video' || !s.bytesReceived) return

					const bits = (s.bytesReceived - (lastBytes.get(s.id) ?? s.bytesReceived)) * 8
					lastBytes.set(s.id, s.bytesReceived)

					// A frozen decoded frame counter means nothing is being produced, even for a static scene (the headset sends at FPS regardless).
					const decoded = s.framesDecoded ?? 0
					if (decoded > (lastDecoded.get(s.id) ?? 0)) moved = true
					lastDecoded.set(s.id, decoded)

					const slot = mids.indexOf(s.mid)
					if (slot < 0) return
					videos[slot] = {
						fps: s.framesPerSecond ?? 0,
						width: s.frameWidth ?? 0,
						height: s.frameHeight ?? 0,
						kbps: seconds ? Math.round(bits / 1000 / seconds) : 0,
						jitter: Math.round((s.jitter ?? 0) * 1000),
					}
				})

				stalledTicks = moved ? 0 : stalledTicks + 1
				setStalled(stalledTicks >= STALL_AFTER_TICKS)
				setStats({ latency: rtt, videos })
			}, 1000)

			try {
				const settings = await fetchSettings()
				if (pc !== peer) return

				setLines(settings.maxCameras)

				// Only the first time after the page opens, not on every reconnect.
				if (!introShown.current) {
					const hasIntro = settings.introName !== '' || settings.introImage
					if (settings.introImage) await preloadImage('/lancast/intro.png')
					if (pc !== peer) return

					introShown.current = true
					if (hasIntro) {
						setIntro({ introName: settings.introName, introImage: settings.introImage })
					} else {
						setBooted(true)
						openIntroGate()
					}
				}

				const code = newCode()
				channelRef.current = openControlChannel(peer, (message) => {
					if (pc !== peer) return
					if (message.type === 'state') setHeadset(message.state)
					if (message.type === 'cameras') {
						const count = Math.min(settings.maxCameras, Math.max(1, message.count))
						setScene((prev) => ({ cameras: count, epoch: message.epoch ?? prev?.epoch ?? 0 }))
					}
					if (message.type === 'controls') {
						pending.current = {}
						menusVersion.current = message.version
						setControls(message.menus)
					}
					if (message.type === 'value') {
						// A newer pick of ours is still on its way, so this answers an older one. The newer answer follows.
						const waiting = unanswered(message.id)
						if (waiting > 0) pending.current[message.id].count = waiting - 1
						if (waiting <= 1) setControls((list) => withValue(list, message.id, message.value))
					}
				})
				await negotiate(
					peer,
					settings.maxCameras,
					code,
					settings.pairing ? () => { if (pc === peer) setPairing({ phase: 'waiting', code }) } : null,
				)
			} catch (err) {
				if (pc !== peer) return
				setStatus('failed')

				// A no is a no, retrying every 2s would bury the headset's user in popups. Timing out just waits for a click.
				if (err instanceof HeadsetError && err.status === 403) {
					setPairing({ phase: 'denied' })
				} else if (err instanceof HeadsetError && err.status === 408) {
					setPairing({ phase: 'timeout' })
				} else if (err instanceof HeadsetError && err.status === 429) {
					setPairing({ phase: 'none' })
					setNote('Another viewer is being approved')
					setError('Another viewer is being approved, trying again soon')
					scheduleRetry(BUSY_RETRY_MS)
				} else {
					setPairing({ phase: 'none' })
					setNote('Reconnecting')
					setError((err as Error).message)
					scheduleRetry()
				}
			}
		}

		retryNow.current = connect
		connect()

		return () => {
			stopped = true
			clearTimeout(retryTimer)
			clearInterval(statsTimer)
			pc?.close()
			pc = null
		}
	}, [])

	// The top level menu is what makes the drawer worth opening.
	const hasControls = (shown.find((m) => m.id === 0)?.items.length ?? 0) > 0
	// The same menus as the headset's: draw those, so a value shows the moment it changes. Different ones are mid fade, the old ones stay.
	const drawn = controlsSignature(controls) === controlsSignature(shown) ? controls : shown
	// The menu this viewer is in: the last one of its trail that still exists (a menu can go away under it), else the top level.
	const path: ControlMenu[] = []
	for (const id of trail) {
		const menu = drawn.find((m) => m.id === id)
		if (!menu) break
		path.push(menu)
	}
	const top = drawn.find((m) => m.id === 0)
	const current = path.length > 0 ? path[path.length - 1] : top
	// What a Back row says: Back to the menu before this one.
	const parentTitle = (path.length > 1 ? path[path.length - 2] : top)?.title ?? ''
	// Every control of the menu, on one line, in the order the scene lists them.
	const items = current?.items ?? []
	const drawerOpen = hasControls && drawer !== 'closed'

	// Same buttons again (the same scene reloaded): nothing to show. Different ones: the row fades out, then they swap and it fades in.
	useEffect(() => {
		if (controlsSignature(controls) === controlsSignature(shown)) {
			setFadedOut(false)
			return
		}

		// Nothing drawn yet, so nothing to fade out.
		if (shown.every((m) => m.items.length === 0)) {
			setShown(controls)
			return
		}

		setFadedOut(true)
		const timer = window.setTimeout(() => {
			setShown(controls)
			setFadedOut(false)
		}, CONTROLS_FADE_MS)
		return () => clearTimeout(timer)
	}, [controls])

	// A new scene, even one with the same number of cameras: the grid fades out, the layout swaps, and it fades in once the new picture is there.
	useEffect(() => {
		if (!scene) return

		// The first scene after connecting, nothing is drawn yet so there's nothing to fade out.
		if (!shownScene) {
			setShownScene(scene)
			return
		}

		if (scene.cameras === shownScene.cameras && scene.epoch === shownScene.epoch) return

		setGridFaded(true)

		// A panel for the old scene's select has nothing to do with the new one.
		setListFor(null)
		setTrail([])
		setNavDir(null)
		let cancelled = false
		const timer = window.setTimeout(async () => {
			setShownScene(scene)

			// The tiles for the new layout are shown a moment after this, their first new frame is what we wait for.
			await waitForNewFrames(videoRefs.current.slice(0, scene.cameras), FRAME_WAIT_MAX_MS)
			if (!cancelled) setGridFaded(false)
		}, GRID_FADE_MS)

		return () => {
			cancelled = true
			clearTimeout(timer)
		}
	}, [scene])

	// Buttons can't do anything while the headset is away or between scenes.
	const ready = status === 'connected' && (headset === null || headset === 'live')

	// D shows the numbers, F goes fullscreen, C pins the controls drawer open (and closed again).
	useEffect(() => {
		const onKey = (e: KeyboardEvent) => {
			if (e.ctrlKey || e.metaKey || e.altKey) return
			if (e.key === 'd' || e.key === 'D') setShowStats((shown) => !shown)
			if (e.key === 'f' || e.key === 'F') toggleFullscreen()
			if ((e.key === 'c' || e.key === 'C') && hasControls) setDrawer((d) => (d === 'pinned' ? 'closed' : 'pinned'))
		}
		window.addEventListener('keydown', onKey)
		return () => window.removeEventListener('keydown', onKey)
	}, [hasControls])

	// The whole page goes fullscreen, not just the videos, or the drawer and the messages would vanish with it.
	const toggleFullscreen = () => (document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen())

	// The mouse near the bottom edge, or over the drawer, opens it. It closes a second after the mouse is gone, unless it's pinned.
	useEffect(() => {
		if (!hasControls) return

		let closeTimer: number | undefined
		const scheduleClose = () => {
			if (closeTimer !== undefined) return
			closeTimer = window.setTimeout(() => {
				closeTimer = undefined
				setDrawer((d) => (d === 'open' && !listOpen.current ? 'closed' : d))
			}, DRAWER_CLOSE_MS)
		}
		const onMove = (e: MouseEvent) => {
			const near = e.clientY > window.innerHeight - DRAWER_EDGE_PX || drawerRef.current?.contains(e.target as Node)
			if (near) {
				clearTimeout(closeTimer)
				closeTimer = undefined
				setDrawer((d) => (d === 'closed' ? 'open' : d))
			} else {
				scheduleClose()
			}
		}

		window.addEventListener('mousemove', onMove)
		document.documentElement.addEventListener('mouseleave', scheduleClose)
		return () => {
			clearTimeout(closeTimer)
			window.removeEventListener('mousemove', onMove)
			document.documentElement.removeEventListener('mouseleave', scheduleClose)
		}
	}, [hasControls])

	// A new menu starts at the beginning of the line, wherever the last one was scrolled to.
	const openMenu = (id: number) => {
		lineRef.current?.scrollTo({ left: 0 })
		setNavDir('next')
		setTrail([...path.map((m) => m.id), id])
	}
	const goBack = () => {
		lineRef.current?.scrollTo({ left: 0 })
		setNavDir('prev')
		setTrail(path.slice(0, -1).map((m) => m.id))
	}

	// Escape goes back a menu while the drawer is open, unless a list panel is open: that closes first.
	useEffect(() => {
		const onKey = (e: KeyboardEvent) => {
			if (e.key === 'Escape' && drawerOpen && !listOpen.current && path.length > 0) goBack()
		}
		window.addEventListener('keydown', onKey)
		return () => window.removeEventListener('keydown', onKey)
	})

	// The list panel only shows while the headset is live. The drawer's auto close waits while it's open.
	const listControl = ready ? items.find((c) => c.id === listFor && c.kind === 'select' && c.style === 'list') : undefined
	useEffect(() => {
		listOpen.current = listControl !== undefined
	}, [listControl])

	// Sends a pick or a flip (1 for on) to the headset. The page shows it right away, and the headset's answer puts it back if it didn't take it.
	const choose = (id: number, index: number) => {
		if (channelRef.current?.readyState !== 'open') return
		pending.current[id] = { count: unanswered(id) + 1, until: performance.now() + PICK_ANSWER_MS }
		setControls((list) => withValue(list, id, index))
		channelRef.current.send(JSON.stringify({ v: 1, type: 'select', id, value: index, version: menusVersion.current }))
	}

	// Sends the press to the headset and runs it there. Nothing comes back, the scene or the stream changing is the answer.
	const press = (id: number) => {
		if (channelRef.current?.readyState !== 'open') return
		channelRef.current.send(JSON.stringify({ v: 1, type: 'press', id, version: menusVersion.current }))
		setResting(true)
		window.setTimeout(() => setResting(false), PRESS_COOLDOWN_MS)
	}

	// White and nothing else until the intro is decided, so the loading text and the videos never flash before it.
	const overlay: Overlay | null = !booted && !intro && !waited
		? { kind: 'blank' }
		// No frames while a scene fades is expected, so it isn't a stall.
		: overlayFor({ pairing, connected: status === 'connected', headset, stalled: stalled && !gridFaded, note })

	// Two per row, and an odd last one sits in the middle of its row.
	const rows = Math.ceil(cameras / 2)
	const column = (i: number) => {
		if (cameras === 1) return '1 / span 4'
		return i === cameras - 1 && cameras % 2 === 1 ? '2 / span 2' : 'span 2'
	}

	return (
		<>
			<div id="grid" className={gridFaded || headset === 'switching' ? 'fading' : ''} onDoubleClick={toggleFullscreen} style={{ gridTemplateRows: `repeat(${rows}, 1fr)` }}>
				{Array.from({ length: lines }, (_, i) => {
					const video = stats?.videos[i]
					return (
						<div key={i} className="tile" hidden={i >= cameras} style={{ gridColumn: column(i) }}>
							<video
								ref={(el) => {
									videoRefs.current[i] = el
									if (el && streams.current[i] && el.srcObject !== streams.current[i]) el.srcObject = streams.current[i]
								}}
								autoPlay
								muted
								playsInline
								controls={false}
							/>
							{showStats && video && (
								<div className="label">
									<span>Camera {i + 1}</span>
									<span>{video.width}×{video.height}</span>
									<span>{video.fps} fps</span>
									<span>{video.kbps} kbps</span>
									<span>{video.jitter} ms jitter</span>
								</div>
							)}
						</div>
					)
				})}
			</div>
			{/* Always there, so it can fade away instead of the videos popping in when it goes. */}
			<div id="overlay" className={overlay ? '' : 'gone'}>
				{overlay?.kind === 'loading' && (
					<div className="text pulse">{overlay.text}</div>
				)}
				{overlay?.kind === 'code' && (
					<>
						<div className="code">{overlay.code.slice(0, 3)}-{overlay.code.slice(3)}</div>
						<div className="hint">Approve this code in the headset <Icon name="headset" /></div>
					</>
				)}
				{overlay?.kind === 'message' && (
					<>
						<div className="text">{MESSAGES[overlay.reason].text} {createElement(MESSAGES[overlay.reason].icon)}</div>
						{/* Only a timeout can be retried, a no stays a no. */}
						{overlay.reason === 'timeout' && <button type="button" onClick={() => retryNow.current()}>Try again <Icon name="retry" /></button>}
					</>
				)}
			</div>
			{/* Always there, so it can slide away when a scene has no buttons, and slide back when it does. */}
			<div id="drawer" ref={drawerRef} className={[drawerOpen && 'open', !hasControls && 'empty'].filter(Boolean).join(' ')}>
				<button type="button" className="handle" aria-label="Controls" disabled={!hasControls} onClick={() => setDrawer((d) => (d === 'closed' ? 'pinned' : 'closed'))}>
					<Icon name="up" />
				</button>
				{/* Not while fading either: the ids would already reach the next scene's controls. */}
				{/* One line that scrolls sideways when it doesn't fit. A mouse wheel scrolls it too. */}
				<div
					ref={lineRef}
					className={fadedOut ? 'content fading' : 'content'}
					inert={!drawerOpen || fadedOut}
					onWheel={(e) => {
						if (Math.abs(e.deltaY) > Math.abs(e.deltaX)) e.currentTarget.scrollLeft += e.deltaY
					}}
				>
					<div key={current?.id ?? 0} className={navDir ? `page slide-${navDir}` : 'page'}>
						{path.length > 0 && <BackPill title={parentTitle} disabled={!ready} onBack={goBack} />}
						{items.map((control) => {
							const key = controlKey(control)
							switch (control.kind) {
								case 'submenu':
									return <SubmenuPill key={key} control={control} disabled={!ready} onOpen={() => openMenu(control.target)} />
								case 'toggle':
									return <TogglePill key={key} control={control} on={control.value !== 0} disabled={!ready} onToggle={(on) => choose(control.id, on ? 1 : 0)} />
								case 'select':
									return <SelectPill key={key} control={control} value={control.value} disabled={!ready} onPick={(index) => choose(control.id, index)} onOpenList={() => setListFor(control.id)} />
								default:
									return <ButtonPill key={key} control={control} disabled={!ready || resting} onPress={() => press(control.id)} />
							}
						})}
					</div>
				</div>
			</div>
			{/* Outside the drawer, whose transform would otherwise make it the panel's frame instead of the page. */}
			{listControl && (
				<SelectModal
					control={listControl}
					value={listControl.value}
					onPick={(index) => choose(listControl.id, index)}
					onClose={() => setListFor(null)}
				/>
			)}
			{intro && (
				<div id="intro" onAnimationEnd={(e) => { if (e.target === e.currentTarget) finishIntro() }}>
					<div className="content">
						{intro.introImage && <img src="/lancast/intro.png" alt="" />}
						{intro.introName && <div className="name">{intro.introName}</div>}
					</div>
				</div>
			)}
			{showStats && (
				<div id="debug">
					<span>{status}</span>
					{stats && <span>{stats.latency} ms net-latency</span>}
					{error && <span>{error}</span>}
				</div>
			)}
		</>
	)
}

export default App
