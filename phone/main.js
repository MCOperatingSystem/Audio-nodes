// SPDX-License-Identifier: GPL-3.0-or-later
import { h, fill, icon, phone, keep, home, go, back, screen, tabs, sheet, confirm, toast, show, ib, button, card, pad, head, row, toggle, field, input, search, slider, picker, choose, progress, empty, size, Problem } from './kit/kit.js'

const W = 200                          // how wide a node is; its height depends on what it says
const HIDDEN = ['Open folder', 'Open log', 'Folder', 'Also type into active app', 'Device name']   // (things of a computer)
const GROUP_ICONS = { Inputs: 'mic', Outputs: 'volume_up', 'Voice cleanup': 'auto', Privacy: 'visibility_off', 'Volume & dynamics': 'graphic_eq', 'Tone & pitch': 'tune', Effects: 'casino', Speech: 'language', Video: 'videocam', Routing: 'link', Logic: 'toggle_on', Numbers: 'speed' }
let s = { nodes: [], wires: [], running: false }, live = {}, types = []
const node = id => s.nodes.find(n => n.id === id)
const engine = (what, more) => phone.call('engine', { what, more: more || {} })
/** Asks the engine for a change and shows what's there now. */
async function change(what, more) {
  s = await engine(what, more)
  draw()
  if (s.asks) await answer(s.asks)
  return s
}

/** A node's button asked for a file or a text. */
async function answer(q) {
  let text = null
  if (q.kind === 'file') {
    const [f] = await phone.pick(q.types)
    if (f) text = await phone.call('take', { path: f.path, name: f.name })
  } else text = await typed(q.title, q.text)
  await change('answer', { text })
}
function typed(title, text, { lines, ok = 'OK' } = {}) {
  const box = lines ? h('textarea.input', { rows: 5, value: text }) : input(text, null, { autocapitalize: 'sentences' })
  const p = sheet(title, box, button(ok, () => p.close(box.value), { kind: 'wide' }))
  if (!lines) box.onkeydown = e => { if (e.key === 'Enter') p.close(box.value) }
  setTimeout(() => box.focus(), 250)
  return p.done.then(v => v === undefined ? null : v)
}

// ---------------------------------------------------------------- the canvas

const canvas = h('div.canvas'), world = h('div.world'), wires = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), notice = h('div.notice')
const start = h('button.start'), nothing = h('div.nothing')
wires.setAttribute('class', 'wires')
world.append(wires); canvas.append(world, nothing, notice)
let view = keep.get('view', { x: 90, y: 60, k: 1 }), cards = new Map(), wiring = null

const place = () => { world.style.transform = `translate(${view.x}px,${view.y}px) scale(${view.k})` }
const at = e => { const r = canvas.getBoundingClientRect(); return { x: (e.clientX - r.left - view.x) / view.k, y: (e.clientY - r.top - view.y) / view.k } }
const high = id => cards.has(id) ? cards.get(id).offsetHeight : 90
const spread = (i, n) => W * (i + 1) / (n + 1)

/** Where a wire ends on a node: inputs on top, outputs at the bottom, switches and settings on the left. */
function inAt(n, port) { const i = n.ins.findIndex(p => p.port === port); return i < 0 ? { x: n.x, y: n.y + 26, side: true } : { x: n.x + spread(i, n.ins.length), y: n.y } }
function outAt(n, port) { const i = Math.max(0, n.outs.findIndex(p => p.port === port)); return { x: n.x + spread(i, n.outs.length), y: n.y + high(n.id) } }
function curve(a, b) {
  const d = Math.max(36, Math.min(120, Math.abs(b.y - a.y) / 2 + Math.abs(b.x - a.x) / 6))
  return b.side ? `M${a.x} ${a.y}C${a.x} ${a.y + d} ${b.x - d} ${b.y} ${b.x} ${b.y}` : `M${a.x} ${a.y}C${a.x} ${a.y + d} ${b.x} ${b.y - d} ${b.x} ${b.y}`
}
const line = (cls, d) => { const p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); p.setAttribute('class', cls); p.setAttribute('d', d); return p }

function drawWires() {
  wires.textContent = ''
  s.wires.forEach((w, i) => {
    const a = node(w.from), b = node(w.to)
    if (!a || !b) return
    const d = curve(outAt(a, w.port), inAt(b, w.into))
    const fat = line('fat', d)
    fat.dataset.wire = i
    wires.append(line('wire ' + w.kind, d), fat)
    if (w.into > 2) { const p = inAt(b, w.into), c = document.createElementNS('http://www.w3.org/2000/svg', 'circle'); c.setAttribute('cx', p.x); c.setAttribute('cy', p.y); c.setAttribute('r', 5); c.setAttribute('class', 'end ' + w.kind); wires.append(c) }
  })
}

const port = (p, n, i, of, cls) => h('span.port', { class: cls + ' ' + p.kind, style: { left: spread(i, of) + 'px' }, 'data-port': p.port, 'data-node': n.id, role: 'button', 'aria-label': cls === 'out' ? `Wire from ${n.title}: ${p.name}` : `Into ${n.title}: ${p.name}` },
  h('i'), of > 1 && of < 6 && h('b', p.name))

function make(n) {
  if (n.type === 'note') {
    const text = (n.settings[0].value || 'Tap to write something')
    return h('div.node.note', { 'data-id': n.id }, n.named && h('div.name', n.title), h('div.text', text))
  }
  return h('div.node', { 'data-id': n.id, class: n.works ? '' : 'off' },
    n.ins.map((p, i) => port(p, n, i, n.ins.length, 'in')),
    h('div.name', n.title.replace(/ \(.*/, '')), h('div.say', summary(n)),
    n.type === 'preview' && h('div.picture'), h('div.level', h('i')),
    n.outs.map((p, i) => port(p, n, i, n.outs.length, 'out')))
}
/** What a node says about itself while nothing runs: its first settings. */
function summary(n) {
  if (!n.works) return 'Only works on a computer'
  const p = n.settings.filter(p => !HIDDEN.includes(p.name) && p.kind !== 'Button').slice(0, 2)
  return p.map(p => p.kind === 'Float' ? `${p.name} ${p.shown}` : p.kind === 'Toggle' ? `${p.name}: ${p.value ? 'on' : 'off'}` : p.kind === 'Text' ? (p.value ? p.value.split('/').pop() : p.label) : p.shown).join(' · ').replace(/[()]/g, '')
}

function draw() {
  world.querySelectorAll('.node').forEach(e => e.remove())
  cards = new Map()
  for (const n of s.nodes) {
    const c = make(n)
    c.style.transform = `translate(${n.x}px,${n.y}px)`
    cards.set(n.id, c)
    world.append(c)
  }
  fill(nothing, !s.nodes.length && [icon('graphic_eq'), h('div.title', 'No nodes yet'), h('div', 'Start from an example, or press + and wire nodes together yourself.'),
    button('Examples', layoutsPage, { icon: 'layers' })])
  drawWires()
  running()
  for (const l of Object.values(live)) sayLive(l)
  markWiring()
  controls && controls.isConnected && drawControls()
}
function running() {
  start.className = 'start' + (s.running ? ' on' : '')
  start.setAttribute('aria-label', s.running ? 'Stop' : 'Start')
  fill(start, icon(s.running ? 'stop' : 'play_arrow'), s.running ? 'Stop' : 'Start')
  start.style.display = s.nodes.length ? '' : 'none'
}

/** Everything in sight. */
function fit() {
  if (!s.nodes.length || !canvas.clientWidth) return
  const x0 = Math.min(...s.nodes.map(n => n.x)), y0 = Math.min(...s.nodes.map(n => n.y))
  const w = Math.max(...s.nodes.map(n => n.x)) + W - x0, t = Math.max(...s.nodes.map(n => n.y + high(n.id))) - y0
  view.k = Math.max(0.5, Math.min(1.1, (canvas.clientWidth - 40) / w, (canvas.clientHeight - 130) / t))
  view.x = (canvas.clientWidth - w * view.k) / 2 - x0 * view.k
  view.y = 30 - y0 * view.k
  place(); keep.set('view', view)
}

// ---- fingers

const down = new Map()
let drag = null
canvas.onpointerdown = e => {
  if (e.target.closest('button')) return
  canvas.setPointerCapture(e.pointerId)
  down.set(e.pointerId, { x: e.clientX, y: e.clientY })
  if (down.size === 2) { if (drag && drag.temp) drag.temp.remove(); drag = { kind: 'zoom', ...pair() }; return }
  if (down.size > 2) return
  const p = e.target.closest('.port.out'), n = e.target.closest('.node'), w = e.target.closest('.fat')
  const from = { sx: e.clientX, sy: e.clientY, moved: false }
  if (p) drag = { ...from, kind: 'wire', id: +p.dataset.node, port: +p.dataset.port }
  else if (n) { const it = node(+n.dataset.id); drag = { ...from, kind: 'node', id: it.id, x: it.x, y: it.y, into: e.target.closest('.port.in') } }
  else drag = { ...from, kind: 'pan', x: view.x, y: view.y, wire: w && +w.dataset.wire }
}
const pair = () => { const [a, b] = [...down.values()], r = canvas.getBoundingClientRect(); return { far: Math.hypot(a.x - b.x, a.y - b.y), mx: (a.x + b.x) / 2 - r.left, my: (a.y + b.y) / 2 - r.top } }
canvas.onpointermove = e => {
  if (!down.has(e.pointerId) || !drag) return
  down.set(e.pointerId, { x: e.clientX, y: e.clientY })
  if (drag.kind === 'zoom') {
    if (down.size < 2) return
    const now = pair(), k = Math.max(0.25, Math.min(2.2, view.k * now.far / drag.far))
    view.x = now.mx - (drag.mx - view.x) * k / view.k; view.y = now.my - (drag.my - view.y) * k / view.k; view.k = k
    Object.assign(drag, now)
    return place()
  }
  const dx = e.clientX - drag.sx, dy = e.clientY - drag.sy
  if (!drag.moved && Math.hypot(dx, dy) < 9) return
  drag.moved = true
  if (drag.kind === 'pan') { view.x = drag.x + dx; view.y = drag.y + dy; place() }
  if (drag.kind === 'node') {
    const n = node(drag.id)
    if (!n) return
    n.x = drag.x + dx / view.k; n.y = drag.y + dy / view.k
    cards.get(n.id).style.transform = `translate(${n.x}px,${n.y}px)`
    drawWires()
  }
  if (drag.kind === 'wire') {
    const n = node(drag.id)
    if (!n) return
    if (!drag.temp) wires.append(drag.temp = line('wire going ' + n.outs.find(o => o.port === drag.port).kind, ''))
    drag.temp.setAttribute('d', curve(outAt(n, drag.port), at(e)))
    const over = under(e)
    for (const [id, c] of cards) c.classList.toggle('over', id === over && id !== drag.id)
  }
}
const under = e => { const n = document.elementsFromPoint(e.clientX, e.clientY).map(x => x.closest && x.closest('.node')).find(Boolean); return n ? +n.dataset.id : 0 }
canvas.onpointerup = canvas.onpointercancel = e => {
  if (!down.delete(e.pointerId)) return
  const d = drag
  if (d && d.kind === 'zoom') { if (!down.size) { drag = null; keep.set('view', view) } return }
  drag = null
  if (!d) return
  if (d.temp) d.temp.remove()
  for (const c of cards.values()) c.classList.remove('over')
  if (e.type === 'pointercancel') return
  if (d.kind === 'wire') { if (d.moved) { const to = under(e); if (to && to !== d.id) connect(d.id, d.port, to) } else { wiring = wiring && wiring.id === d.id && wiring.port === d.port ? null : { id: d.id, port: d.port }; markWiring() } }
  else if (d.kind === 'node') {
    const n = node(d.id)
    if (!n) return
    if (d.moved) { n.x = Math.round(n.x / 10) * 10; n.y = Math.round(n.y / 10) * 10; cards.get(n.id).style.transform = `translate(${n.x}px,${n.y}px)`; drawWires(); engine('move', { to: [[n.id, n.x, n.y]] }) }
    else if (wiring) { const w = wiring; stopWiring(); if (n.id !== w.id) connect(w.id, w.port, n.id) }
    else openNode(n.id)
  } else if (d.moved) keep.set('view', view)
  else if (wiring) stopWiring()
  else if (d.wire != null) cut(s.wires[d.wire])
}

// ---- wires

/** Tapping an output: the next node tapped gets the wire. */
function markWiring() {
  const n = wiring && node(wiring.id)
  if (!n) wiring = null
  canvas.classList.toggle('wiring', !!wiring)
  for (const [id, c] of cards) c.classList.toggle('from', !!wiring && id === wiring.id)
  fill(notice, wiring && [h('span', `Tap the node ${n.title.replace(/ \(.*/, '')} should go into`), button('Cancel', stopWiring, { kind: 'plain small' })])
  notice.style.display = wiring ? '' : 'none'
}
function stopWiring() { wiring = null; markWiring() }

async function connect(from, out, to) {
  const fits = await engine('fits', { from, port: out, to })
  const kind = node(from).outs.find(o => o.port === out).kind
  if (!fits.length) return toast(`${node(to).title.replace(/ \(.*/, '')} can't use ${{ Audio: 'sound', Video: 'a picture', Text: 'text', Language: 'a language', Number: 'a number', Binary: 'an on/off signal' }[kind]}.`)
  const into = fits.length === 1 ? fits[0][0] : await choose('What should it go into?', fits, null, { search: false })
  if (into === undefined) return
  try { await change('connect', { from, port: out, to, into }) } catch (e) { toast(e.message) }
}
async function cut(w) {
  if (await confirm('Take this wire off?', `${node(w.from).title} goes into ${node(w.to).title}.`, 'Take it off')) await change('disconnect', w)
}

// ---------------------------------------------------------------- one node

let opened = null
function setting(n, i, small) {
  const p = n.settings[i], set = (value, label) => engine('set', { id: n.id, setting: i, value, label })
  const whole = async (value, label) => { s = await set(value, label); draw() }
  if (p.kind === 'Float') {
    const shown = h('button.shown', p.shown)
    const back = v => p.log ? Math.log(v / p.min) / Math.log(p.max / p.min) : (v - p.min) / ((p.max - p.min) || 1)
    const to = f => p.log ? p.min * Math.pow(p.max / p.min, f) : p.min + f * (p.max - p.min)
    let next = null, going = false
    const send = async v => { next = v; if (going) return; going = true; try { while (next !== null) { const v = next; next = null; p.value = v; shown.textContent = p.shown = await set(v) } } finally { going = false } }
    const bar = slider(back(p.value) * 1000, v => send(to(v / 1000)), { max: 1000 })
    bar.setAttribute('aria-label', p.name)
    shown.onclick = async () => {
      const t = await typed(p.name + (p.unit ? ` (${p.unit})` : ''), String(+p.value.toFixed(p.decimals)))
      const v = t == null ? NaN : parseFloat(t.replace(',', '.'))
      if (isNaN(v)) return
      await send(Math.max(p.min, Math.min(p.max, v)))
      bar.value = back(p.value) * 1000
    }
    const el = h('div.float', h('div.pair', h('span', small ? n.title : p.name), shown), bar)
    el.moves = v => { if (going || document.activeElement === bar && down.size) return; p.value = v; bar.value = back(v) * 1000; if (p.wired) shown.textContent = +v.toFixed(p.decimals) + (p.unit ? ' ' + p.unit : '') }
    if (p.wired) el.append(h('div.dim', 'A wire sets this.'))
    return el
  }
  if (p.kind === 'Toggle') {
    const t = toggle(small ? n.title : p.name, p.value, v => { p.value = v; whole(v) }, p.wired && 'A wire sets this.')
    t.moves = v => { if (v !== p.value) { p.value = v; t.classList.toggle('on', v); t.setAttribute('aria-checked', String(v)) } }
    return t
  }
  if (p.kind === 'Choice') {
    const b = h('button.input.pick', h('div', p.label || 'Choose'), icon('keyboard_arrow_down'))
    b.onclick = async () => {
      const list = await engine('options', { id: n.id, setting: i })
      const v = await choose(small ? n.title : p.name, list, p.value)
      if (v === undefined) return
      const label = list.find(o => o[0] === v)[1]
      await whole(v, label)
      b.firstChild.textContent = label; p.value = v
      if (opened && opened.id === n.id) opened.fill()
    }
    return field(small ? n.title : p.name, b)
  }
  if (p.kind === 'Button') return button(p.name, async () => { await change('press', { id: n.id, setting: i }); if (opened && opened.id === n.id) opened.fill() }, { kind: 'tonal wide' })
  // text: told to the engine when it's finished, like Enter on a computer
  const box = p.lines || n.type === 'textin' || n.type === 'note' ? h('textarea.input', { rows: 4, value: p.value, placeholder: p.label.replace('click', 'tap') }) : input(p.value, null, { placeholder: p.label.replace('click', 'tap') })
  let was = p.value
  const done = () => { if (box.value !== was) { was = p.value = box.value; return whole(box.value) } }
  box.addEventListener('blur', done)
  return h('div', field(small ? n.title : p.name, box), n.type === 'textin' && h('div.gap', h('i'), button('Send', async () => { was = p.value = box.value; await whole(box.value); toast(s.running ? 'Sent' : 'Press Start first, then send.') }, { kind: 'tonal wide', icon: 'send' })))
}

function openNode(id) {
  let n = node(id)
  if (!n) return
  const say = h('div.status'), body = h('div.gap')
  const link = (w, other) => row({ icon: 'link', name: other.title, about: { Audio: 'Sound', Video: 'Picture', Text: 'Text', Language: 'Language', Number: 'Number', Binary: 'On / off' }[w.kind] + (w.into > 2 && w.to === id ? ` → ${w.into === 3 ? 'on / off' : w.into >= 100 ? n.settings[w.into - 100].name : 'bit ' + (w.into - 10)}` : ''),
    end: ib('close', `Take the wire to ${other.title} off`, async () => { await change('disconnect', w); fillIt() }) })
  let parts = []
  const fillIt = () => {
    n = node(id)
    if (!n) return p.close()
    parts = n.settings.map((x, i) => HIDDEN.includes(x.name) || x.name === 'Show preview' ? null : setting(n, i))
    const wired = s.wires.filter(w => w.from === id || w.to === id)
    fill(body, say, parts, !n.works && h('div.dim', 'This node came with a layout from a computer.'),
      wired.length > 0 && [head('Wires'), h('div.card.flat', wired.map(w => link(w, node(w.from === id ? w.to : w.from))))],
      h('div.tools',
        n.outs.length > 0 && tool('link', 'Wire', () => { p.close(); wiring = { id, port: n.outs[0].port }; markWiring() }),
        tool('edit', 'Rename', async () => { const t = await typed('Name', n.title, { ok: 'Rename' }); if (t !== null) { await change('name', { id, text: t }); p.close(); openNode(id) } }),
        n.control && tool('category', 'Group', async () => { const t = await typed('Group on the Controls page', n.group); if (t !== null) await change('group', { id, text: t }) }),
        tool('content_copy', 'Copy', async () => { p.close(); await change('copy', { id }) }),
        tool('delete', 'Delete', async () => { p.close(); await change('remove', { ids: [id] }); undoable('Deleted') })))
    moves(live[id])
  }
  const moves = l => {
    if (!l) return
    say.textContent = l[2]; say.className = 'status' + (l[3] ? ' bad' : ''); say.style.display = l[2] ? '' : 'none'
    parts.forEach((x, i) => { if (x && x.moves && l[5][i] != null) x.moves(l[5][i]) })
  }
  const p = sheet(n.title, body)
  opened = { id, fill: fillIt, moves }
  p.done.then(() => { document.activeElement && document.activeElement.blur(); if (opened && opened.id === id) opened = null })
  fillIt()
}
const tool = (i, name, f) => h('button.tool', { onclick: f }, h('span', icon(i)), name)
function undoable(text) {
  const t = h('div.undo', h('span', text), button('Undo', async () => { t.remove(); await change('undo') }, { kind: 'plain small' }))
  document.querySelectorAll('.undo').forEach(x => x.remove())
  canvas.append(t)
  setTimeout(() => t.remove(), 4500)
}

async function addNode() {
  const box = h('div.in.list'), find = search('Search', q => list(q))
  const p = sheet('Add a node')
  const list = q => {
    const words = q.toLowerCase().split(/\s+/).filter(Boolean)
    const groups = types.map(g => [g, g.types.filter(t => words.every(w => (t.name + ' ' + g.name).toLowerCase().includes(w)))]).filter(g => g[1].length)
    fill(box, groups.map(([g, l]) => [h('div.head', g.name), l.map(t => row({ icon: GROUP_ICONS[g.name] === 'auto' ? 'graphic_eq' : GROUP_ICONS[g.name], name: t.name.replace(/ \(.*/, ''), about: (t.name.match(/\((.*)\)/) || [])[1], end: null, onclick: () => p.close(t) }))]), !groups.length && h('div.empty', 'Nothing found'))
  }
  p.el.insertBefore(find, p.in); p.in.replaceWith(box); p.el.style.height = '100%'
  list('')
  const t = await p.done
  if (!t) return
  // below the lowest thing in sight, so the next wire goes down
  const mid = { x: (canvas.clientWidth / 2 - view.x) / view.k - W / 2, y: (canvas.clientHeight / 3 - view.y) / view.k }
  while (s.nodes.some(n => Math.abs(n.x - mid.x) < W && Math.abs(n.y - mid.y) < 100)) mid.y += 50
  await change('add', { type: t.type, x: Math.round(mid.x / 10) * 10, y: Math.round(mid.y / 10) * 10 })
}

// ---------------------------------------------------------------- running

start.onclick = async () => {
  start.disabled = true
  try {
    if (!s.running) {
      if (s.nodes.some(n => n.type === 'mic') && !await phone.allow(['RECORD_AUDIO'])) toast('Without the microphone, the Microphone node stays silent. You can allow it in the phone\'s settings.')
      if (s.nodes.some(n => n.type === 'camera') && !await phone.allow(['CAMERA'])) toast('Without the camera, the Camera node stays dark. You can allow it in the phone\'s settings.')
      const loud = path('mic', 'out')
      if (loud && !keep.get('told', false)) {
        if (!await confirm('Put on headphones', 'The microphone goes to the speaker here. Without headphones it hears itself and whistles.', 'Start')) return
        keep.set('told', true)
      }
    }
    s = await phone.call('run', { on: !s.running })
    draw()
  } finally { start.disabled = false }
}
/** Is there a way along the wires from one type of node to another? */
function path(a, b) {
  const seen = new Set(), next = s.nodes.filter(n => n.type === a).map(n => n.id)
  while (next.length) {
    const id = next.pop()
    if (seen.has(id)) continue
    seen.add(id)
    if (node(id).type === b) return true
    for (const w of s.wires) if (w.from === id && w.kind === 'Audio') next.push(w.to)
  }
}

function sayLive(l) {
  const c = cards.get(l[0]), n = node(l[0])
  if (!c || !n || n.type === 'note') return
  const say = c.querySelector('.say'), text = l[2] && (s.running || l[3] || n.type === 'file' || n.type === 'videofile') ? l[2] : summary(n)
  if (say.textContent !== text) say.textContent = text
  say.classList.toggle('bad', l[3])
  c.querySelector('.level > i').style.transform = `scaleX(${s.running ? l[1] : 0})`
  c.classList.toggle('lit', s.running && l[4])
}
let pictures = 0
async function watch() {
  try {
    if (!document.hidden) {
      const now = await phone.call('live')
      if (now.running !== s.running) { s.running = now.running; running() }
      for (const l of now.nodes) {
        live[l[0]] = l
        const n = node(l[0])
        sayLive(l)
        if (n) l[5].forEach((v, i) => { if (v != null && n.settings[i] && !(opened && opened.id === n.id)) n.settings[i].value = v })
      }
      if (opened) opened.moves(live[opened.id])
      const lines = wires.querySelectorAll('.wire:not(.going)'), lit = new Set(now.lit)
      lines.forEach((w, i) => w.classList.toggle('lit', s.running && lit.has(i)))
      if (controls && controls.isConnected) for (const c of controls.parts) if (live[c.id] && c.el.moves) c.el.moves(live[c.id][5][0])
      if (s.running) for (const n of s.nodes) if (n.type === 'preview') showPicture(n.id)
    }
  } catch (e) { console.warn(e.message) }
  setTimeout(watch, s.running ? 90 : 500)
}
/** The Preview node's newest picture, one at a time. */
function showPicture(id) {
  const box = cards.get(id).querySelector('.picture')
  if (box.busy) return
  box.busy = true
  const i = new Image()
  i.onload = () => { const had = box.firstChild; fill(box, i); box.busy = false; if (!had) drawWires() }
  i.onerror = () => { setTimeout(() => { box.busy = false }, 500) }
  i.src = `/~/preview/${id}?size=480&n=${++pictures}`
}

// ---------------------------------------------------------------- the main screens

const bottom = now => tabs([['Nodes', 'graphic_eq', nodesPage], ['Controls', 'tune', controlsPage], ['Recordings', 'mic', recordingsPage], ['Layouts', 'layers', layoutsPage]], now)

function nodesPage() {
  controls = null
  home(screen({ title: 'Audio Nodes', big: true, flush: true, tabs: bottom('Nodes'), actions: [
    ib('undo', 'Undo', () => change('undo')),
    ib('grid_view', 'Tidy up', async () => { await change('tidy', { heights: sizes() }); await stand(); fit(); undoable('Tidied up') }),
    ib('fullscreen', 'Show everything', fit)] },
  canvas, start, h('button.fab', { 'aria-label': 'Add a node', onclick: addNode }, icon('add'))))
  place(); draw()
}
const sizes = () => Object.fromEntries(s.nodes.map(n => [n.id, high(n.id)]))
/** The computer version tidies from left to right; on a phone it goes from top to bottom. */
async function stand() {
  const x0 = Math.min(...s.nodes.map(n => n.x)), y0 = Math.min(...s.nodes.map(n => n.y))
  const columns = [...new Set(s.nodes.map(n => n.x))].sort((a, b) => a - b), at = new Map()
  let y = 0
  for (const c of columns) { at.set(c, y); y += Math.max(...s.nodes.filter(n => n.x === c).map(n => high(n.id))) + 56 }
  // side by side: what was above each other gets a node's width each
  for (const n of s.nodes) { const x = n.x; n.x = Math.round((n.y - y0) * (W + 30) / 130); n.y = at.get(x) }
  for (const c of at.values()) {
    const line = s.nodes.filter(n => n.y === c).sort((a, b) => a.x - b.x)
    for (let i = 1; i < line.length; i++) line[i].x = Math.max(line[i].x, line[i - 1].x + W + 24)
  }
  for (const n of s.nodes) { n.x += x0; n.y += y0 }
  await engine('move', { to: s.nodes.map(n => [n.id, n.x, n.y]) })
  draw()
}

let controls = null
function controlsPage() {
  controls = h('div.gap.controls')
  controls.parts = []
  home(screen({ title: 'Controls', big: true, tabs: bottom('Controls'), actions: runButton() }, controls))
  drawControls()
}
function runButton() {
  const b = h('button.button.small', { onclick: async () => { await start.onclick(); look() } }), look = () => { b.classList.toggle('tonal', s.running); fill(b, icon(s.running ? 'stop' : 'play_arrow'), s.running ? 'Stop' : 'Start') }
  look()
  return b
}
function drawControls() {
  const all = s.nodes.filter(n => n.control)
  if (controls.contains(document.activeElement) && document.activeElement.matches('input,textarea') && controls.parts.length === all.length) return
  controls.parts = all.map(n => ({ id: n.id, group: n.group, el: setting(n, 0, true) }))
  const groups = [...new Set(controls.parts.map(p => p.group))].sort()
  fill(controls, groups.map(g => [g && head(g.split('/').join(' › ')), h('div.card', controls.parts.filter(p => p.group === g).map(p => p.el.matches('.row') ? p.el : h('div.inset', p.el)))]),
    !all.length && empty('tune', 'Nothing to control yet', 'On/off, Number, Language and Text input nodes show up here as big switches and sliders.'))
}

const when = t => { const d = new Date(t * 1000), now = new Date(), time = d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }); return d.toDateString() === now.toDateString() ? 'Today, ' + time : d.toLocaleDateString([], { day: 'numeric', month: 'short', year: d.getFullYear() === now.getFullYear() ? undefined : 'numeric' }) + ', ' + time }
const long = n => { n = Math.round(n); return `${Math.floor(n / 60)}:${String(n % 60).padStart(2, '0')}` }
async function recordingsPage() {
  controls = null
  const box = h('div.gap')
  home(screen({ title: 'Recordings', big: true, tabs: bottom('Recordings') }, box))
  const look = list => fill(box, list.length ? h('div.card', list.map(r => row({
    icon: { video: 'movie', text: 'article', sound: 'music_note' }[r.kind], name: r.name.replace(/\.\w+$/, ''),
    about: r.going ? 'Recording now' : [when(r.time), r.seconds != null && long(r.seconds), size(r.size)].filter(Boolean).join(' · '), onclick: () => openRecording(r, look) })))
    : empty('mic', 'No recordings yet', 'What the Save and Recorder nodes write lands here.'))
  look(await phone.call('recordings'))
}
async function openRecording(r, look) {
  if (r.going) return toast('Press Stop first.')
  const address = r.kind === 'text' ? '' : await phone.stream('recording/' + encodeURIComponent(r.name))
  const words = r.kind === 'text' ? await (await fetch('/~/recording/' + encodeURIComponent(r.name))).text() : ''
  const work = async f => { const bar = progress(null); p.in.prepend(bar); try { return await f() } finally { bar.remove() } }
  const again = async list => { p.close(); look(await list) }
  const p = sheet(r.name.replace(/\.\w+$/, ''),
    r.kind === 'text' ? h('div.mono.copyable.words', words) : h(r.kind === 'video' ? 'video' : 'audio', { src: address, controls: true, playsInline: true }),
    button('Save to this phone', () => work(async () => { const x = await phone.save(r.path, r.name, r.mime, false); toast(`Saved in ${x.where}`) }), { kind: 'wide', icon: 'download' }),
    h('div.buttons', button('Send', () => work(async () => phone.share({ path: r.path, mime: r.mime })), { kind: 'tonal', icon: 'share' }),
      r.kind === 'sound' && button('Send as MP3', () => work(async () => phone.share({ path: await phone.call('as_mp3', { name: r.name }), mime: 'audio/mpeg' })), { kind: 'tonal' })),
    h('div.buttons', button('Rename', async () => { const t = await typed('Name', r.name.replace(/\.\w+$/, ''), { ok: 'Rename' }); if (t) again(phone.call('rename_recording', { name: r.name, to: t })) }, { kind: 'tonal', icon: 'edit' }),
      button('Delete', async () => { if (await confirm('Delete this recording?', '', 'Delete', { danger: true })) again(phone.call('delete_recording', { name: r.name })) }, { kind: 'danger', icon: 'delete' })))
}

async function layoutsPage() {
  controls = null
  const box = h('div.gap')
  home(screen({ title: 'Layouts', big: true, tabs: bottom('Layouts'), actions: ib('folder_open', 'Open a layout file', openFile) }, box))
  const use = async (l, imported) => {
    if (s.nodes.length && !await confirm(`Open ${l.name}?`, 'It takes the place of the nodes you have now. Undo brings them back.', 'Open')) return
    s = await phone.call('use_layout', { path: l.path })
    live = {}
    nodesPage(); fit()
    if (imported) { await change('tidy', { heights: sizes() }); await stand(); fit() }
    undoable(`${l.name} is open`)
  }
  async function openFile() { const [f] = await phone.pick(['*/*']); if (f) await use({ name: f.name.replace(/\.atm$/i, ''), path: f.path }, true) }
  const look = l => fill(box,
    h('div.buttons', button('Save this one', async () => { const t = await typed('Name of the layout', '', { ok: 'Save' }); if (t) { look(await phone.call('save_layout', { name: t })); toast('Saved') } }, { kind: 'tonal', icon: 'save', disabled: !s.nodes.length }),
      button('New', async () => { if (s.nodes.length && !await confirm('Start with nothing?', 'Undo brings the nodes you have now back.', 'New')) return; s = await phone.call('new_layout'); nodesPage() }, { kind: 'tonal', icon: 'add' })),
    l.own.length > 0 && [head('Yours'), h('div.card', l.own.map(x => row({ icon: 'layers', name: x.name, about: x.about, onclick: () => use(x),
      end: ib('more_vert', `More for ${x.name}`, e => { e.stopPropagation(); const p = sheet(x.name, button('Send to a computer', () => { p.close(); phone.share({ path: x.path, mime: 'application/octet-stream' }) }, { kind: 'tonal wide', icon: 'share' }),
        button('Delete', async () => { p.close(); if (await confirm(`Delete ${x.name}?`, '', 'Delete', { danger: true })) look(await phone.call('delete_layout', { path: x.path })) }, { kind: 'danger wide', icon: 'delete' })) }) })))],
    head('Examples'), h('div.card', l.starts.map(x => row({ icon: 'graphic_eq', name: x.name, about: x.about, onclick: () => use(x) }))),
    h('div.dim', 'Layouts from Audio Nodes on a computer open here too: press the folder at the top.'))
  look(await phone.call('layouts'))
}

// a sound or video sent from another app: onto the canvas
phone.on('files', async files => {
  nodesPage()
  for (const f of files) {
    const video = /^video/.test(f.mime), kept = await phone.call('take', { path: f.path, name: f.name })
    await change('add', { type: video ? 'videofile' : 'file', x: 0, y: Math.min(0, ...s.nodes.map(n => n.y)) - 140 })
    await engine('set', { id: s.added, setting: 0, value: kept })
    s = await engine('layout'); draw(); fit()
  }
})

document.body.classList.add('audio-nodes')
export const started = (async () => {
  types = await engine('types')
  s = await engine('layout')
  if (s.nodes.length) { nodesPage(); if (!keep.get('view')) fit() } else await layoutsPage()
  phone.call('tidy_files')
  watch()
})()
