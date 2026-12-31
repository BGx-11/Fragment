// Run with node tests/WebsiteChecks.cjs [path-to-published-zip].
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const { createHash } = require('node:crypto')
const { checkParts } = require('../website/checks.js')

const cases = [
  [['a.7z.003', 'a.7z.002', 'a.7z.001'], 'match'],
  [['a.7z.002', 'a.7z.003'], 'a.7z.001'],
  [['a.zip.001', 'a.zip.003'], 'a.zip.002'],
  [['a.part1.rar', 'a.part3.rar'], 'a.part2.rar'],
  [['a.part01.rar', 'A.PART02.RAR'], 'match'],
  [['a.part001.rar', 'a.part002.rar'], 'match'],
  [['a.000', 'a.001'], 'match'],
  [['a.zip', 'a.z01', 'a.z03'], 'a.z02'],
  [['a.z01', 'a.z02'], 'a.zip'],
  [['a.rar', 'a.r01'], 'a.r00'],
  [['a.rar', 'a.r00', 'a.r01'], 'match'],
  [['a.rar', ...Array.from({length: 100}, (_, i) => 'a.r' + String(i).padStart(2, '0')), 'a.s00'], 'match'],
  [['a.7z.001', 'b.7z.002'], 'Different sets'],
  [['a.001', 'a.99999999'], 'out of range'],
  [['a.001', 'a.0001'], 'Duplicate'],
  [['a.001', 'a.0002'], 'Inconsistent numbering'],
  [['a.zip'], 'No numbered parts'],
  [['a.001'], 'Only one part'],
  [[], 'No files selected'],
]
for (const [names, expected] of cases) {
  const { state, title, detail } = checkParts(names)
  if (expected === 'match') assert.equal(state, expected, detail)
  else {
    assert.equal(state, 'warning', names.join(', '))
    assert.ok((title + ' ' + detail).includes(expected), detail)
  }
}

const root = path.join(__dirname, '..', 'website')
const html = fs.readFileSync(path.join(root, 'index.html'), 'utf8')
const meta = JSON.parse(html.match(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/)[1])
const tag = 'v' + meta.softwareVersion
const release = 'https://github.com/BGx-11/Fragment/releases/'
assert.equal(meta.downloadUrl, release + 'download/' + tag + '/Fragment-Windows-x64.zip')
assert.equal(meta.releaseNotes, release + 'tag/' + tag)
assert.equal(html.split('href="' + meta.downloadUrl + '"').length - 1, 2)
assert.ok(html.includes('href="' + release + 'download/' + tag + '/SHA256SUMS.txt"'))
const ids = Array.from(html.matchAll(/\sid="([^"]+)"/g), match => match[1])
assert.equal(new Set(ids).size, ids.length, 'Duplicate id')
for (const [, url] of html.matchAll(/\s(?:src|href)="([^"]+)"/g)) {
  if (url.startsWith('#')) assert.ok(ids.includes(url.slice(1)), url)
  else if (!url.includes(':')) assert.ok(fs.existsSync(path.join(root, url)), url)
}
const checksum = html.match(/id="checksum">([a-f0-9]{64})</)[1]
if (process.argv[2]) {
  const hash = createHash('sha256').update(fs.readFileSync(process.argv[2])).digest('hex')
  assert.equal(hash, checksum, 'Release ZIP and website checksum differ')
}
console.log(cases.length + ' split file cases, links and release metadata passed for ' + tag)
