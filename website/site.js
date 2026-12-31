const motion = matchMedia('(prefers-reduced-motion: no-preference)')
const stack = document.querySelector('.archive-stack')
stack.disabled = false
const dragNote = stack.querySelector('.drag-note')
dragNote.hidden = false
let drag
let suppressClick = false
function setPacked(packed) {
  stack.setAttribute('aria-pressed', String(packed))
  dragNote.querySelector('span').textContent = packed ? 'Drag to unzip' : 'Drag to zip'
}
stack.addEventListener('click', event => {
  if (event.detail && suppressClick) return
  setPacked(stack.getAttribute('aria-pressed') !== 'true')
})
stack.addEventListener('pointerdown', event => {
  if (!event.isPrimary || event.button !== 0) return
  suppressClick = false
  drag = { x: event.clientX, packed: stack.getAttribute('aria-pressed') === 'true', id: event.pointerId }
  stack.setPointerCapture(event.pointerId)
})
stack.addEventListener('pointermove', event => {
  if (drag?.id !== event.pointerId) return
  const dx = event.clientX - drag.x
  if (Math.abs(dx) < 6 && !suppressClick) return
  suppressClick = true
  levelStack()
  drag.fraction = Math.min(1, Math.max(0, Number(drag.packed) - dx / (stack.offsetWidth * 0.21)))
  if (!motion.matches) return
  stack.classList.add('dragging')
  stack.style.setProperty('--pack', drag.fraction)
})
function endDrag(event) {
  if (drag?.id !== event.pointerId) return
  if (event.type === 'pointerup' && suppressClick) setPacked(drag.fraction >= 0.5)
  stack.classList.remove('dragging')
  stack.style.removeProperty('--pack')
  drag = null
}
for (const type of ['pointerup', 'pointercancel', 'lostpointercapture']) stack.addEventListener(type, endDrag)

// Move the whole assembly as a single object. No animation loop runs at rest.
let tiltFrame = 0
function levelStack() {
  cancelAnimationFrame(tiltFrame)
  stack.style.removeProperty('--pitch')
  stack.style.removeProperty('--yaw')
}
stack.addEventListener('pointermove', ({ pointerType, clientX, clientY }) => {
  if (drag || !motion.matches || pointerType !== 'mouse') return
  cancelAnimationFrame(tiltFrame)
  tiltFrame = requestAnimationFrame(() => {
    const box = stack.getBoundingClientRect()
    stack.style.setProperty('--pitch', (0.5 - (clientY - box.top) / box.height) * 11 + 'deg')
    stack.style.setProperty('--yaw', ((clientX - box.left) / box.width - 0.5) * 14 + 'deg')
  })
})
stack.addEventListener('pointerleave', levelStack)
stack.addEventListener('pointercancel', levelStack)
motion.addEventListener('change', levelStack)

const menu = document.querySelector('.menu')
const nav = document.querySelector('#navigation')
const isOpen = () => menu.getAttribute('aria-expanded') === 'true'
function setMenu(open) {
  menu.setAttribute('aria-expanded', String(open))
  menu.setAttribute('aria-label', open ? 'Close menu' : 'Open menu')
  if (open) nav.querySelector('a').focus({ preventScroll: true })
}
menu.addEventListener('click', () => setMenu(!isOpen()))
document.addEventListener('click', (event) => {
  if (isOpen() && !menu.contains(event.target)) setMenu(false)
})
document.addEventListener('keydown', (event) => {
  if (event.key === 'Escape' && isOpen()) {
    setMenu(false)
    menu.focus()
  }
})
document.querySelector('header').addEventListener('focusout', (event) => {
  if (event.relatedTarget && !event.currentTarget.contains(event.relatedTarget)) setMenu(false)
})
matchMedia('(max-width:760px)').addEventListener('change', () => setMenu(false))

// A direct link to a question should always show the answer, even on repeat clicks.
function openQuestion(hash) {
  const target = document.getElementById(hash.slice(1))
  if (target instanceof HTMLDetailsElement) target.open = true
}
document.querySelectorAll('a[href^="#"]').forEach((link) => {
  link.addEventListener('click', () => openQuestion(link.hash))
})
window.addEventListener('hashchange', () => openQuestion(location.hash))
openQuestion(location.hash)

const steps = [...document.querySelectorAll('.steps details')]
const shots = [...document.querySelectorAll('.stage .shot')]
const viewer = document.querySelector('#viewer')
const zoom = viewer.querySelector('img')
const controls = document.querySelectorAll('.tour-controls')
let slide = 0

function selectStep(index) {
  slide = (index + steps.length) % steps.length
  steps.forEach((step, i) => {
    step.open = i === slide
    shots[i].hidden = i !== slide
  })
  const title = steps[slide].querySelector('summary').textContent.trim().replace(/^\d+\s*/, '')
  controls.forEach(bar => {
    bar.querySelector('.count').textContent = (slide + 1) + ' / ' + steps.length + '  ·  ' + title
  })
  if (viewer.open) {
    const photo = shots[slide].querySelector('img')
    zoom.alt = photo.alt
    zoom.src = photo.src
  }
}
controls.forEach(bar => {
  bar.hidden = false
  bar.querySelectorAll('[data-step]').forEach(button => {
    button.addEventListener('click', () => selectStep(slide + Number(button.dataset.step)))
  })
})
steps.forEach((step, index) => {
  step.querySelector('summary').addEventListener('click', event => {
    event.preventDefault()
    selectStep(index)
  })
})
shots.forEach((shot, i) => {
  shot.addEventListener('click', () => {
    viewer.showModal()
    selectStep(i)
  })
})
selectStep(0)
viewer.addEventListener('close', () => shots[slide].focus({preventScroll: true}))
viewer.querySelector('.dismiss').addEventListener('click', () => viewer.close())
for (const panel of document.querySelectorAll('dialog')) {
  panel.addEventListener('click', event => {
    if (event.target !== panel) return
    const box = panel.getBoundingClientRect()
    if (event.clientX < box.left || event.clientY < box.top || event.clientX > box.right || event.clientY > box.bottom) panel.close()
  })
}
for (const area of [document.querySelector('#how'), viewer]) {
  area.addEventListener('keydown', event => {
    if (event.altKey || event.ctrlKey || event.metaKey || !['ArrowLeft', 'ArrowRight'].includes(event.key)) return
    event.preventDefault()
    selectStep(slide + (event.key === 'ArrowRight' ? 1 : -1))
    if (event.target.closest('summary')) steps[slide].querySelector('summary').focus()
    if (event.target.closest('.shot')) shots[slide].focus()
  })
  let touch
  area.addEventListener('touchstart', e => {
    touch = e.touches.length === 1 ? e.touches[0] : null
  }, { passive: true })
  area.addEventListener('touchend', e => {
    if (!touch) return
    const dx = e.changedTouches[0].clientX - touch.clientX
    const dy = e.changedTouches[0].clientY - touch.clientY
    if (Math.abs(dx) > 52 && Math.abs(dx) > Math.abs(dy) * 2) selectStep(slide + (dx < 0 ? 1 : -1))
    touch = null
  })
  area.addEventListener('touchcancel', () => { touch = null })
}

// Measurements from Checks.exe --zip64, in the same display units as the app.
// The final archive deletion is separate from the progressive checkpoints.
const readings = [
  '0 MB',
  '410.38 MB',
  '821.63 MB',
  '1.2 GB',
  '1.61 GB',
  '2.01 GB',
  '2.41 GB',
  '2.81 GB',
  '3.21 GB',
  '3.61 GB',
]
const range = document.querySelector('#progress')
const meter = document.querySelector('.meter')
const returned = document.querySelector('#returned')
const play = document.querySelector('.play-test')
const playLabel = play.querySelector('span')
let playback = null
let firstPlay = true
let roll
range.disabled = false
play.hidden = false
function updateMeter(animate = true) {
  const pct = range.valueAsNumber
  const reading = readings[pct / 10]
  document.querySelector('#percent').textContent = pct + '%'
  returned.value = reading
  document.querySelector('.reclaim').style.setProperty('--fill', pct / 100)
  document.querySelector('#reclaimed').textContent = reading + ' returned'
  range.setAttribute('aria-valuetext', pct + '% extracted, ' + reading + ' reclaimed')
  if (!animate) return
  meter.classList.remove('running')
  roll?.cancel()
  if (motion.matches) {
    roll = returned.animate(
      [
        { opacity: 0.75, transform: 'translateY(4px)' },
        { opacity: 1, transform: 'none' },
      ],
      180,
    )
  }
}
updateMeter(false)

// Playback steps through measured checkpoints only. Scrubbing takes control immediately.
function pauseTest() {
  clearInterval(playback)
  playback = null
  play.removeAttribute('data-playing')
  playLabel.textContent = range.value === range.max ? 'Replay' : 'Play test'
}
play.addEventListener('click', () => {
  if (playback !== null) return pauseTest()
  if (firstPlay || range.value === range.max) range.value = range.min
  firstPlay = false
  play.setAttribute('data-playing', '')
  playLabel.textContent = 'Pause'
  updateMeter()
  playback = setInterval(() => {
    range.stepUp()
    updateMeter()
    if (range.value === range.max) pauseTest()
  }, 700)
})
range.addEventListener('input', () => {
  firstPlay = false
  pauseTest()
  updateMeter()
})
range.addEventListener('pointerdown', pauseTest)
document.addEventListener('visibilitychange', () => {
  if (document.hidden) pauseTest()
})
motion.addEventListener('change', pauseTest)
if ('IntersectionObserver' in window) {
  const visible = new IntersectionObserver(([entry]) => {
    if (!entry.isIntersecting && playback !== null) pauseTest()
  })
  visible.observe(meter)
}

// Start once on entry. All content stays visible if scripting or motion is off.
function revealSections() {
  if (!motion.matches || !('IntersectionObserver' in window)) return
  const observer = new IntersectionObserver(
    (entries) => {
      for (const { target, isIntersecting, intersectionRatio } of entries) {
        if (!isIntersecting) continue
        if (target.matches('.stage')) {
          if (intersectionRatio < 0.35) continue
          target.classList.add('demonstrating')
        }
        observer.unobserve(target)
        if (target === meter) {
          if (!meter.contains(document.activeElement)) meter.classList.add('running')
          continue
        }
        const items = target.matches('.formats') ? target.querySelectorAll('li') : [target]
        items.forEach((item, index) => {
          const distance = item.matches('.stage') ? 32 : 16
          item.animate(
            [
              { opacity: 0.24, translate: '0 ' + distance + 'px' },
              { opacity: 1, translate: '0 0' },
            ],
            {
              duration: 540,
              delay: index * 55,
              easing: 'cubic-bezier(.18,.83,.23,1)',
              fill: 'backwards',
            },
          )
        })
      }
    },
    { threshold: [0.08, 0.35] },
  )
  document
    .querySelectorAll(
      '.formats,.eyebrow,h2,.stage,.instructions,.meter,.questions details,.install .primary,#verify',
    )
    .forEach((element) => observer.observe(element))
  motion.addEventListener(
    'change',
    () => {
      observer.disconnect()
      roll?.cancel()
    },
    { once: true },
  )
}
revealSections()

let reset
const status = document.querySelector('.manual [role=status]')
const copyButtons = document.querySelectorAll('.hash button')
function resetCopy() {
  copyButtons.forEach((button) => {
    button.removeAttribute('data-copied')
    button.querySelector('use').setAttribute('href', '#i-copy')
  })
  status.textContent = ''
}
copyButtons.forEach((button) => {
  button.addEventListener('click', async () => {
    clearTimeout(reset)
    resetCopy()
    const code = button.previousElementSibling
    try {
      await navigator.clipboard.writeText(code.textContent)
      button.querySelector('use').setAttribute('href', '#i-check')
      button.setAttribute('data-copied', '')
      status.textContent = 'Copied to clipboard.'
    } catch {
      const selection = window.getSelection()
      selection.selectAllChildren(code)
      status.textContent = 'Text selected. Copy it from your browser menu.'
    }
    reset = setTimeout(resetCopy, 3000)
  })
})
