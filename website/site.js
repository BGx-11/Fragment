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
const shots = [...document.querySelectorAll('.shot')]
steps.forEach((step, index) => {
  step.addEventListener('toggle', () => {
    if (!step.open) return
    steps.forEach((other) => {
      if (other !== step) other.open = false
    })
    shots.forEach((shot, i) => {
      shot.hidden = i !== index
    })
  })
})
const dialog = document.querySelector('dialog')
const zoom = dialog.querySelector('img')
shots.forEach((shot) => {
  shot.addEventListener('click', () => {
    const photo = shot.querySelector('img')
    zoom.alt = photo.alt
    zoom.src = photo.src
    dialog.showModal()
  })
})
dialog.addEventListener('click', (event) => {
  if (event.target === dialog) dialog.close()
})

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
range.disabled = false
function updateMeter() {
  const pct = range.valueAsNumber
  const reading = readings[pct / 10]
  document.querySelector('#percent').textContent = pct + '%'
  document.querySelector('#returned').value = reading
  document.querySelector('.bars').style.setProperty('--fill', pct + '%')
  range.setAttribute('aria-valuetext', pct + '% extracted, ' + reading + ' reclaimed')
}
range.addEventListener('input', updateMeter)
updateMeter()

let reset
const status = document.querySelector('#verify [role=status]')
const copyButtons = document.querySelectorAll('.hash button')
function resetCopy() {
  copyButtons.forEach((button) => button.querySelector('use').setAttribute('href', '#i-copy'))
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
      status.textContent = 'Copied to clipboard.'
    } catch {
      const selection = window.getSelection()
      selection.selectAllChildren(code)
      status.textContent = 'Text selected. Copy it from your browser menu.'
    }
    reset = setTimeout(resetCopy, 3000)
  })
})
