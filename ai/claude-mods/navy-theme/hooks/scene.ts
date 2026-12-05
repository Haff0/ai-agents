// A dim, wide view of a moonlit beach: rolling surf, a small beer party and a few bathers.

const n = (value: number): string => String(Math.round(value * 10) / 10)

// Fixed seed, so the sea and the sky look the same on every draw.
const random = (() => {
  let seed = 11
  return (): number => {
    seed = (seed * 16807) % 2147483647
    return seed / 2147483647
  }
})()

const HORIZON = 420

// Where the water meets the sand.
const shore = (x: number): number => 742 + 30 * Math.sin(x / 250 + 0.6) + 9 * Math.sin(x / 83)

const stars = Array.from({ length: 120 }, (_, i) => {
  const x = random() * 1600
  const y = random() ** 1.2 * 380
  const r = 0.5 + random() ** 4 * 1.4
  const kind = i % 8 === 0 ? ' class="star"' : i % 13 === 0 ? ' class="star late"' : ''
  return `<circle${kind} cx="${n(x)}" cy="${n(y)}" r="${n(r)}" opacity="${n(0.2 + random() * 0.55)}"/>`
}).join('')

// Ripples shrink and crowd together toward the horizon.
const ripples = (count: number, color: string, opacity: number, lift: number): string => {
  const bands = Array.from({ length: 7 }, () => '')
  for (let i = 0; i < count; i += 1) {
    const depth = random() ** 1.5
    const y = HORIZON + 4 + depth * 320
    const width = 7 + depth * 62 * (0.4 + random())
    const x = random() * 1660 - 60
    if (y > shore(x) - 14) {
      continue
    }
    const band = Math.min(6, Math.floor(depth * 7))
    bands[band] += `M${n(x)} ${n(y + lift * depth * 4)}q${n(width / 2)} ${n(-lift * (0.8 + depth * 4))} ${n(width)} 0`
  }
  return bands
    .map((d, i) => `<path d="${d}" fill="none" stroke="${color}" stroke-width="${n(0.7 + i * 0.42)}" stroke-opacity="${opacity}" stroke-linecap="round"/>`)
    .join('')
}

// The moon's broken reflection.
const glitter = (className: string): string => {
  let strokes = ''
  for (let i = 0; i < 90; i += 1) {
    const depth = random() ** 1.15
    const y = HORIZON + 3 + depth * 290
    const spread = 14 + depth * 170
    const width = 3 + random() * (8 + depth * 34)
    const x = 1080 + (random() - 0.5) * (random() + 0.35) * spread - width / 2
    strokes += `<rect x="${n(x)}" y="${n(y)}" width="${n(width)}" height="${n(0.9 + depth * 1.8)}" rx="1" opacity="${n(0.75 - depth * 0.45)}"/>`
  }
  return `<g class="${className}" fill="#b9d4df">${strokes}</g>`
}

// One breaking wave: a ragged, tapered crest with a dark face under it.
const breaker = (from: number, to: number, rise: number, thickness: number): string => {
  const top: string[] = []
  const bottom: string[] = []
  const face: string[] = []
  const steps = Math.ceil((to - from) / 14)
  for (let i = 0; i <= steps; i += 1) {
    const t = i / steps
    const x = from + (to - from) * t
    const y = shore(x) - rise + 5 * Math.sin(x / 61) + (random() - 0.5) * 3
    const size = Math.sin(Math.PI * t) * thickness
    top.push(`${n(x)} ${n(y - size * (0.35 + random() * 0.65))}`)
    bottom.unshift(`${n(x)} ${n(y + size * (0.15 + random() * 0.5))}`)
    face.unshift(`${n(x)} ${n(y + size * 2.4)}`)
  }
  return (
    `<path d="M${top.join('L')}L${face.join('L')}Z" fill="#031522" opacity="0.55"/>` +
    `<path d="M${top.join('L')}L${bottom.join('L')}Z" fill="#a8c9d3" opacity="0.5"/>`
  )
}

const shoreLine = (lift: number): string => {
  let d = ''
  for (let x = -20; x <= 1620; x += 20) {
    d += `${d ? 'L' : 'M'}${x} ${n(shore(x) - lift + (random() - 0.5) * 5)}`
  }
  return d
}

const edge = shoreLine(0)

const lace = Array.from({ length: 260 }, () => {
  const x = random() * 1600
  const y = shore(x) - 20 + random() * 22
  return `<ellipse cx="${n(x)}" cy="${n(y)}" rx="${n(1 + random() * 5)}" ry="${n(0.5 + random())}" opacity="${n(0.1 + random() * 0.35)}"/>`
}).join('')

const grains = Array.from({ length: 220 }, () => {
  const x = random() * 1600
  const y = shore(x) + 26 + random() * (975 - shore(x))
  return `<circle cx="${n(x)}" cy="${n(y)}" r="${n(0.6 + random() * 1.3)}" opacity="${n(0.1 + random() * 0.22)}"/>`
}).join('')

const frond = (x: number, y: number, bendX: number, bendY: number, tipX: number, tipY: number): string => {
  let leaves = ''
  for (let t = 0.06; t < 0.97; t += 0.045) {
    const u = 1 - t
    const px = u * u * x + 2 * u * t * (x + bendX) + t * t * (x + tipX)
    const py = u * u * y + 2 * u * t * (y + bendY) + t * t * (y + tipY)
    const dx = 2 * u * bendX + 2 * t * (tipX - bendX)
    const dy = 2 * u * bendY + 2 * t * (tipY - bendY)
    const size = Math.hypot(dx, dy) || 1
    const ux = dx / size
    const uy = dy / size
    const length = 9 + 38 * Math.sin(Math.PI * t)
    for (const side of [1, -1]) {
      const ex = px + (ux * 0.6 - uy * side * 0.55) * length
      const ey = py + (uy * 0.6 + ux * side * 0.55) * length + length * 0.45
      leaves += `M${n(px)} ${n(py)}Q${n((px + ex) / 2 + ux * 6)} ${n((py + ey) / 2 - 6)} ${n(ex)} ${n(ey)}`
    }
  }
  return `<path d="M${x} ${y}q${bendX} ${bendY} ${tipX} ${tipY}" stroke-width="4"/><path d="${leaves}" stroke-width="3"/>`
}

const palm = (baseX: number, baseY: number, topX: number, topY: number, scale: number): string => {
  const shapes: [number, number, number, number][] = [
    [-80, -90, -200, 10],
    [-90, -20, -150, 110],
    [-30, -130, -100, -100],
    [30, -140, 100, -120],
    [100, -100, 210, -10],
    [100, -20, 165, 105],
  ]
  const fronds = shapes
    .map(([bx, by, tx, ty]) => frond(topX, topY, bx * scale, by * scale, tx * scale, ty * scale))
    .join('')
  return `<path d="M${baseX} ${baseY}Q${baseX - 14} ${(baseY + topY) / 2} ${topX} ${topY}" stroke-width="${n(17 * scale + 3)}"/>${fronds}`
}

type Pose = 'toast' | 'drink' | 'dance' | 'sit'

const mug = (x: number, y: number): string =>
  `<rect x="${x - 6}" y="${y - 8}" width="12" height="16" rx="2" fill="#a96f22"/><rect x="${x - 7}" y="${y - 13}" width="14" height="7" rx="3.5" fill="#b9ad96"/>`

const body = (pose: Pose): { limbs: string; head: [number, number]; mugAt: [number, number] } => {
  if (pose === 'toast') {
    return { limbs: 'M0 -70L-10 0M0 -70L13 0M0 -72V-132M0 -124L-20 -96L-15 -72M0 -124L24 -116L40 -142', head: [0, -156], mugAt: [43, -150] }
  }
  if (pose === 'drink') {
    return { limbs: 'M0 -70L-12 0M0 -70L9 0M0 -72L3 -132M3 -124L-16 -92L-6 -74M3 -124L30 -112L16 -142', head: [1, -156], mugAt: [16, -148] }
  }
  if (pose === 'dance') {
    return { limbs: 'M0 -72L-24 -38L-14 0M0 -72L26 -46L12 -12M0 -74L-4 -132M-4 -124L-32 -140L-36 -180M-4 -124L26 -134L42 -166', head: [-6, -156], mugAt: [-36, -188] }
  }
  return { limbs: 'M0 -34L36 -46L44 0M0 -36L-5 -94M-5 -86L16 -62L36 -72M-5 -86L-22 -54L-14 -36', head: [-6, -118], mugAt: [40, -78] }
}

// A small, distant silhouette with a warm edge on the side facing the fire.
const person = (x: number, y: number, scale: number, pose: Pose, facing: 1 | -1, longHair = false): string => {
  const { limbs, head, mugAt } = body(pose)
  const figure = (color: string): string =>
    `<g fill="${color}" stroke="${color}">` +
    `<path d="${limbs}" fill="none" stroke-width="14" stroke-linecap="round" stroke-linejoin="round"/>` +
    `<circle cx="${head[0]}" cy="${head[1]}" r="17" stroke="none"/>` +
    (longHair ? `<path d="M${head[0] - 17} ${head[1]}q-12 30 -4 44h20Z" stroke="none"/>` : '') +
    '</g>'
  return (
    `<g transform="translate(${x} ${y}) scale(${scale * facing} ${scale})">` +
    '<ellipse cx="4" cy="3" rx="36" ry="6" fill="#000" opacity="0.45"/>' +
    `<g class="move"><g transform="translate(5 -1)">${figure('#a5603a')}</g>${figure('#0a070b')}${mug(mugAt[0], mugAt[1])}</g>` +
    '</g>'
  )
}

const fire = (x: number, y: number, scale: number): string =>
  `<g transform="translate(${x} ${y}) scale(${scale})">` +
  '<ellipse class="glow" cy="-6" rx="190" ry="76" fill="url(#fire)"/>' +
  '<g class="flame">' +
  '<path d="M0 0Q-32 -10 -22 -38Q-14 -28 -9 -30Q-18 -60 8 -86Q6 -58 22 -44Q26 -54 32 -56Q46 -24 28 -10Q16 2 0 0Z" fill="#c4491f"/>' +
  '<path d="M2 -2Q-18 -12 -8 -34Q-2 -24 4 -28Q0 -46 12 -58Q12 -40 22 -28Q32 -6 2 -2Z" fill="#e89b3a"/>' +
  '</g>' +
  '<path d="M-36 8L34 -6M-32 -6L36 8" stroke="#24130e" stroke-width="9" stroke-linecap="round"/>' +
  '</g>'

const bather = (x: number, y: number, scale: number, delay: number): string =>
  `<g transform="translate(${x} ${y}) scale(${scale})"><g class="bob" style="animation-delay:-${delay}s">` +
  '<circle cy="-12" r="11" fill="#07090f"/>' +
  '<path d="M-10 0L-28 -12L-30 -28M10 0L28 -5" fill="none" stroke="#07090f" stroke-width="7" stroke-linecap="round"/>' +
  '<path d="M-24 3q12 -5 24 0t24 0M-40 11q20 -5 40 0t40 0" fill="none" stroke="#a9cbd6" stroke-opacity="0.45" stroke-width="2" stroke-linecap="round"/>' +
  '</g></g>'

const lights = (x1: number, x2: number, y: number): string => {
  let bulbs = ''
  for (let i = 1; i < 14; i += 1) {
    const t = i / 14
    const x = x1 + (x2 - x1) * t
    const by = y + 2 * t * (1 - t) * 38 + 4
    bulbs += `<circle cx="${n(x)}" cy="${n(by)}" r="8" fill="#e8a354" opacity="0.14"/><circle cx="${n(x)}" cy="${n(by)}" r="2.4" fill="#e9b46a"/>`
  }
  return (
    `<path d="M${x1} ${y + 118}V${y - 6}M${x2} ${y + 126}V${y - 6}" stroke="#0b0709" stroke-width="5"/>` +
    `<path d="M${x1} ${y}Q${(x1 + x2) / 2} ${y + 38} ${x2} ${y}" fill="none" stroke="#0b0709" stroke-width="1.5"/>${bulbs}`
  )
}

export const SCENE = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1600 1000" preserveAspectRatio="xMidYMid slice">
<style>
.swell { animation: swell 13s ease-in-out infinite; }
.counter { animation: swell 17s ease-in-out -8s infinite reverse; }
.roll { animation: roll 11s ease-in-out infinite; }
.next { animation-delay: -3.7s; }
.last { animation-delay: -7.4s; }
.tide { animation: tide 11s ease-in-out infinite; }
.glint { animation: shimmer 8s ease-in-out infinite; }
.other { animation: shimmer 8s ease-in-out -4s infinite; }
.star { animation: twinkle 7s ease-in-out infinite; }
.late { animation-delay: -3.5s; }
.bob { animation: bob 6s ease-in-out infinite; }
.move { animation: move 5s ease-in-out infinite; }
.glow { animation: breathe 4s ease-in-out infinite; }
.flame { animation: flame 3s ease-in-out infinite; transform-box: fill-box; transform-origin: 50% 100%; }
.sway { animation: sway 12s ease-in-out infinite; transform-box: fill-box; transform-origin: 40% 100%; }
@keyframes swell { 0%, 100% { transform: translate(-9px, 0px); } 50% { transform: translate(9px, 3px); } }
@keyframes roll { 0% { transform: translateY(-14px); opacity: 0.15; } 55% { opacity: 1; } 100% { transform: translateY(9px); opacity: 0.15; } }
@keyframes tide { 0%, 100% { transform: translateY(-4px); } 50% { transform: translateY(9px); } }
@keyframes shimmer { 0%, 100% { opacity: 0.8; } 50% { opacity: 0.35; } }
@keyframes twinkle { 0%, 100% { opacity: 0.8; } 50% { opacity: 0.2; } }
@keyframes bob { 0%, 100% { transform: translateY(0px); } 50% { transform: translateY(5px); } }
@keyframes move { 0%, 100% { transform: translateY(0px); } 50% { transform: translateY(-4px); } }
@keyframes breathe { 0%, 100% { opacity: 0.9; } 50% { opacity: 0.65; } }
@keyframes flame { 0%, 100% { transform: scale(1, 1); } 50% { transform: scale(0.92, 1.1); } }
@keyframes sway { 0%, 100% { transform: rotate(-0.7deg); } 50% { transform: rotate(0.9deg); } }
</style>
<defs>
<linearGradient id="sky" gradientUnits="userSpaceOnUse" x1="0" y1="0" x2="0" y2="420">
<stop offset="0" stop-color="#010308"/>
<stop offset="0.6" stop-color="#061020"/>
<stop offset="1" stop-color="#15304a"/>
</linearGradient>
<linearGradient id="sea" gradientUnits="userSpaceOnUse" x1="0" y1="420" x2="0" y2="780">
<stop offset="0" stop-color="#112c42"/>
<stop offset="0.18" stop-color="#0a2236"/>
<stop offset="0.6" stop-color="#05192a"/>
<stop offset="1" stop-color="#0b3038"/>
</linearGradient>
<linearGradient id="sand" gradientUnits="userSpaceOnUse" x1="0" y1="720" x2="0" y2="1000">
<stop offset="0" stop-color="#172229"/>
<stop offset="0.2" stop-color="#211c20"/>
<stop offset="1" stop-color="#08070a"/>
</linearGradient>
<radialGradient id="halo">
<stop offset="0" stop-color="#9cc3dc" stop-opacity="0.28"/>
<stop offset="0.4" stop-color="#6c9cc0" stop-opacity="0.08"/>
<stop offset="1" stop-color="#6c9cc0" stop-opacity="0"/>
</radialGradient>
<radialGradient id="mist">
<stop offset="0" stop-color="#4c7894" stop-opacity="0.32"/>
<stop offset="1" stop-color="#4c7894" stop-opacity="0"/>
</radialGradient>
<radialGradient id="fire">
<stop offset="0" stop-color="#e07d36" stop-opacity="0.48"/>
<stop offset="0.45" stop-color="#b8522a" stop-opacity="0.15"/>
<stop offset="1" stop-color="#b8522a" stop-opacity="0"/>
</radialGradient>
</defs>
<rect width="1600" height="1000" fill="url(#sky)"/>
<g fill="#cfe0f2">${stars}</g>
<circle cx="1080" cy="230" r="170" fill="url(#halo)"/>
<circle cx="1080" cy="230" r="27" fill="#c9d8dc"/>
<g fill="#8fa6b4" opacity="0.4"><circle cx="1071" cy="222" r="6"/><circle cx="1089" cy="239" r="4"/></g>
<g fill="url(#mist)" opacity="0.6">
<ellipse cx="960" cy="272" rx="260" ry="10"/><ellipse cx="1210" cy="300" rx="220" ry="8"/><ellipse cx="420" cy="330" rx="380" ry="14"/>
</g>
<path d="M0 421V397L60 386L120 391L190 405L260 402L350 421ZM1330 421L1400 409L1460 411L1530 395L1600 390V421Z" fill="#050d17"/>
<rect y="420" width="1600" height="400" fill="url(#sea)"/>
<ellipse cx="800" cy="421" rx="1000" ry="22" fill="url(#mist)"/>
<g class="swell">${ripples(300, '#4f89a0', 0.36, 1)}</g>
<g class="counter">${ripples(270, '#010b15', 0.62, -1)}</g>
${glitter('glint')}${glitter('other')}
<g class="roll">${breaker(-60, 520, 112, 5)}${breaker(940, 1500, 130, 4)}</g>
<g class="roll next">${breaker(420, 1180, 72, 8)}${breaker(1330, 1700, 80, 6)}</g>
<g class="roll last">${breaker(-80, 700, 36, 10)}${breaker(900, 1650, 40, 9)}</g>
${bather(560, 622, 0.7, 1)}${bather(646, 640, 0.76, 3)}${bather(1270, 690, 0.9, 2)}
<path d="${edge}L1620 1000H-20Z" fill="url(#sand)"/>
<path d="${edge}" fill="none" stroke="#3f7280" stroke-width="30" stroke-opacity="0.16" transform="translate(0 16)"/>
<g class="tide" fill="none" stroke-linecap="round" stroke-linejoin="round">
<path d="${edge}" stroke="#9fc4cc" stroke-width="13" stroke-opacity="0.13"/>
<path d="${edge}" stroke="#c3dde0" stroke-width="2.5" stroke-opacity="0.55"/>
<path d="${shoreLine(15)}" stroke="#a9ccd2" stroke-width="1.5" stroke-opacity="0.3" stroke-dasharray="46 17 12 29 80 21"/>
<g fill="#c3dde0">${lace}</g>
</g>
<g fill="#8a7568">${grains}</g>
${lights(190, 470, 792)}
${fire(335, 912, 0.75)}
${person(236, 912, 0.46, 'toast', 1)}
${person(284, 914, 0.46, 'toast', -1, true)}
${person(402, 920, 0.47, 'sit', -1)}
${person(452, 906, 0.44, 'dance', 1, true)}
${fire(1285, 900, 0.55)}
${person(1225, 902, 0.4, 'sit', 1, true)}
${person(1345, 898, 0.4, 'drink', -1)}
${person(1392, 906, 0.41, 'dance', -1)}
<g fill="none" stroke="#010204" stroke-linecap="round">
<g class="sway">${palm(30, 1030, 96, 610, 0.78)}</g>
${palm(-30, 1030, -6, 760, 0.55)}
<g class="sway late">${palm(1585, 1030, 1540, 690, 0.58)}</g>
</g>
</svg>`
