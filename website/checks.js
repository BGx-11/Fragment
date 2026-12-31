// Match the sets Fragment recognises in Parts.Resolve. Only inspect names here.
// Report the first gap without expanding a potentially huge range of missing numbers.
function checkParts(names) {
  const problem = (title, detail) => ({ title, detail, state: 'warning' })
  if (!names.length) return problem('No files selected', 'Choose all parts of one split archive.')
  if (names.length > 100001) return problem('Too many files', 'Choose just one split archive.')
  const numbers = new Map()
  let family, prefix, main, width, start
  for (const name of names) {
    const numeric = /^(.+)\.(\d{3,8})$/i.exec(name)
    const modern = /^(.+)\.part(\d{1,8})\.rar$/i.exec(name)
    const old = /^(.+)\.(zip|z\d{2,6}|rar|[r-y]\d\d)$/i.exec(name)
    const match = numeric || modern || old
    if (!match) return problem('Unrecognised filename', 'Choose only numbered parts and their matching ZIP or RAR file.')
    const ext = match[2].toLowerCase()
    const kind = numeric ? 'numbered' : modern ? 'part' : ext.startsWith('z') ? 'zip' : 'rar'
    if (family && (kind !== family || match[1].toLowerCase() !== prefix.toLowerCase())) {
      return problem('Different sets selected', 'Select the parts of a single download with the same base name.')
    }
    family = kind
    prefix ??= match[1]
    if (ext === 'zip' || ext === 'rar') {
      if (main) return problem('Duplicate file', 'Select one copy of ' + main + '.')
      main = name
      continue
    }
    const digits = numeric || modern ? ext : ext.slice(1)
    let n = Number(digits)
    if (kind === 'rar') n += 100 * (ext.charCodeAt(0) - 114) + 1
    if (kind === 'zip' && n === 0) return problem('Unexpected numbering', 'Split ZIP files start at .z01.')
    if (n > 99999) return problem('Part number out of range', 'Check the original filenames for this download.')
    if (numbers.has(n)) return problem('Duplicate part number', 'Choose only one copy of each part.')
    numbers.set(n, name)
    if (start === undefined || n < start) {
      start = n
      width = digits.length
    }
  }
  if (!numbers.size) return problem('No numbered parts', 'For a single archive, use Test archive in Fragment.')
  const missing = part => problem('Missing from your selection', 'Look for ' + part + ' in the original download.')
  if ((family === 'rar' || family === 'zip') && !main) return missing(prefix + '.' + family)
  const expected = n => {
    const padded = String(n).padStart(width, '0')
    if (family === 'part') return prefix + '.part' + padded + '.rar'
    if (family === 'zip') return prefix + '.z' + padded
    if (family === 'rar') {
      const group = String.fromCharCode(114 + Math.floor((n - 1) / 100))
      return prefix + '.' + group + String((n - 1) % 100).padStart(2, '0')
    }
    return prefix + '.' + padded
  }
  let index = start === 0 ? 0 : 1
  for (const n of Array.from(numbers.keys()).sort((a, b) => a - b)) {
    if (n !== index) return missing(expected(index))
    if (expected(n).toLowerCase() !== numbers.get(n).toLowerCase()) {
      return problem('Inconsistent numbering', 'Expected ' + expected(n) + '. Check the original names.')
    }
    index++
  }
  if (names.length === 1) return problem('Only one part selected', 'Select the whole set to look for gaps.')
  return {
    state: 'match',
    title: 'No gaps in the selected names',
    detail: names.length + ' files checked. Compare the count with the original download.',
  }
}

// Keep checks usable on static hosting. Neither filenames nor bytes leave this page.
function setupChecks() {
  const parts = document.querySelector('#parts')
  const launch = document.querySelector('.parts-link')
  const reset = parts.querySelector('.reset')
  const sample = parts.querySelector('.sample-button')
  const partResult = parts.querySelector('.result')
  const zipResult = document.querySelector('#verify .result')
  const zipCheck = document.querySelector('.check-zip')
  let checkId = 0

  function report(target, { state, title, detail }) {
    const heading = document.createElement('strong')
    heading.textContent = title
    const text = document.createElement('span')
    text.textContent = detail
    target.dataset.state = state
    target.replaceChildren(heading, text)
  }
  function showParts(names, example = false) {
    const result = checkParts(names)
    if (example) result.detail = 'This example includes ' + names.join(' and ') + '. ' + result.detail
    report(partResult, result)
    reset.hidden = false
  }
  function clearParts() {
    partResult.replaceChildren()
    reset.hidden = true
  }
  if (typeof parts.showModal === 'function') {
    launch.hidden = false
    launch.addEventListener('click', () => parts.showModal())
    parts.querySelector('.dismiss').addEventListener('click', () => parts.close())
    parts.addEventListener('close', clearParts)
    sample.addEventListener('click', () => showParts(['photos.7z.001', 'photos.7z.003'], true))
    reset.addEventListener('click', () => {
      clearParts()
      parts.querySelector('.dropzone').focus()
    })
  }

  if (window.crypto?.subtle && window.File?.prototype.arrayBuffer) zipCheck.hidden = false
  async function verify(files) {
    const id = ++checkId
    const file = files[0]
    // Bound memory even if a visitor accidentally drops a multi-GB archive.
    if (files.length !== 1 || !file.size || file.size > 16 * 1024 * 1024) {
      report(zipResult, {state:'warning', title:'Choose the original Fragment ZIP', detail:'Select just the small Windows download, before unzipping it.'})
      return
    }
    report(zipResult, {state:'pending', title:'Checking the ZIP…', detail:''})
    try {
      const digest = await crypto.subtle.digest('SHA-256', await file.arrayBuffer())
      if (id !== checkId) return
      const value = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('')
      const expected = document.querySelector('#checksum').textContent.trim().toLowerCase()
      report(zipResult, value === expected
        ? {state:'match', title:'Checksum matches', detail:'This ZIP matches the Windows release linked here.'}
        : {state:'warning', title:'Checksum mismatch', detail:'This file differs from the current release. Check the version and download a fresh copy before running it.'})
    } catch {
      if (id === checkId) report(zipResult, {state:'warning', title:'Couldn’t read that file', detail:'Choose it again or check with PowerShell below.'})
    }
  }

  for (const zone of document.querySelectorAll('.dropzone')) {
    const input = document.getElementById(zone.dataset.input)
    const receive = list => {
      const files = Array.from(list)
      if (input.multiple) showParts(files.map(file => file.name))
      else verify(files)
      input.value = ''
    }
    zone.addEventListener('click', () => input.click())
    input.addEventListener('change', () => { if (input.files.length) receive(input.files) })
    zone.addEventListener('dragover', event => {
      if (!event.dataTransfer.types.includes('Files')) return
      event.preventDefault()
      zone.classList.add('over')
    })
    zone.addEventListener('dragleave', () => zone.classList.remove('over'))
    zone.addEventListener('drop', event => {
      event.preventDefault()
      zone.classList.remove('over')
      receive(event.dataTransfer.files)
    })
  }
  // Dropping just outside the target should never replace the page with a file.
  for (const event of ['dragover', 'drop']) {
    window.addEventListener(event, e => {
      if (e.dataTransfer.types.includes('Files')) e.preventDefault()
    })
  }
}
if (typeof module === 'object' && module.exports) module.exports = { checkParts }
else setupChecks()
