import { mkdirSync, writeFileSync } from 'fs'

/** Two seconds of a tone, as a WAV. */
function tone(path) {
  const n = 96000, b = Buffer.alloc(44 + n * 2)
  b.write('RIFF', 0); b.writeUInt32LE(36 + n * 2, 4); b.write('WAVEfmt ', 8); b.writeUInt32LE(16, 16); b.writeUInt16LE(1, 20); b.writeUInt16LE(1, 22)
  b.writeUInt32LE(48000, 24); b.writeUInt32LE(96000, 28); b.writeUInt16LE(2, 32); b.writeUInt16LE(16, 34); b.write('data', 36); b.writeUInt32LE(n * 2, 40)
  for (let i = 0; i < n; i++) b.writeInt16LE(Math.round(9000 * Math.sin(i * 2 * Math.PI * 330 / 48000)), 44 + i * 2)
  writeFileSync(path, b)
}

export default async function (page, t) {
  const pkg = 'org.mcos.audionodes'
  if (t.device) for (const p of ['RECORD_AUDIO', 'CAMERA', 'POST_NOTIFICATIONS']) try { t.adb('shell', 'pm', 'grant', pkg, 'android.permission.' + p) } catch (e) { /* (Android 11 has no POST_NOTIFICATIONS) */ }
  const live = async title => { const [s, l] = await page.evaluate(async () => [await call('engine', { what: 'layout' }), await call('live')]); const n = s.nodes.find(n => n.title.startsWith(title) && !(title === 'Robot' && n.type !== 'onoff')); return l.nodes.find(x => x[0] === n.id) }
  await page.evaluate(async () => { const k = await import('/kit/kit.js'); window.call = k.phone.call })
  const until = async (f, what, ms = 30000) => { const end = Date.now() + ms; while (Date.now() < end) { if (await f()) return; await t.sleep(300) } throw new Error('Never happened: ' + what) }

  // an example, running with the phone's own microphone
  await t.see('Clean voice recording')
  await t.shot('layouts')
  await t.tap('Clean voice recording')
  await page.locator('.node', { hasText: 'Compressor' }).waitFor()   // (the note "is open" can be gone before a slow phone gets to look)
  await t.shot('clean-voice')
  await page.getByLabel('Start', { exact: true }).click()
  await until(async () => { const l = await live('Save'); return /Recording 00:00:0[2-9]/.test(l[2]) }, 'a recording')
  const mic = await live('Microphone')
  t.ok(!mic[3], 'The microphone says: ' + mic[2])
  await t.shot('running')
  await page.getByLabel('Stop', { exact: true }).click()

  // a node's settings, by finger and by typing
  await page.locator('.node', { hasText: 'Compressor' }).click()
  await t.sleep(500)
  await page.locator('.sheet .shown').first().click()
  await page.locator('.sheet input[type=text]').last().fill('-30')
  await t.tap('OK')
  await until(async () => (await live('Compressor'))[5][0] === -30, 'the typed value')
  await t.shot('settings')
  await t.back()
  await t.sleep(500)
  if (await page.locator('.sheet').count()) await t.back()      // (the first one only put the keyboard away)

  // the recording
  await t.tap('Recordings')
  await page.locator('.row', { hasText: 'audio' }).first().click()
  await t.see('Send as MP3')
  await until(() => page.evaluate(() => document.querySelector('audio').duration > 1.5), 'the recording plays')
  await t.shot('recording')
  await t.back()

  // a file through another pitch, out of the speaker, with a node added and wired by hand
  await t.tap('Layouts')
  await t.tap('Change a sound file')
  await t.tap('Open')
  await page.locator('.node:not(.note)', { hasText: 'Audio file' }).first().waitFor()
  mkdirSync('/tmp/an-test', { recursive: true }); tone('/tmp/an-test/song.wav')
  await page.locator('.node:not(.note)', { hasText: 'Audio file' }).click()
  await t.pick(['/tmp/an-test/song.wav'], () => t.tap('Choose file…'))
  await until(async () => /song\.wav.*0:02/.test((await live('Audio file'))[2]) || page.evaluate(async () => (await call('run', { on: true }), false)), 'the file is read')
  await t.back()
  await page.evaluate(async () => call('run', { on: false }))
  await t.press('Add a node')
  await page.locator('.sheet input').fill('echo')
  await t.sleep(300)
  await t.shot('add')
  await page.locator('.sheet .row', { hasText: 'Echo' }).click()
  await page.locator('.node:not(.note)', { hasText: 'Echo' }).waitFor()
  await t.press('Tidy up')
  await t.sleep(800)
  await page.locator('.port.out[aria-label^="Wire from Reverb"]').click()
  await t.see('should go into')
  await t.shot('wiring')
  await page.locator('.node:not(.note)', { hasText: 'Echo' }).click()
  await until(() => page.evaluate(async () => { const s = await call('engine', { what: 'layout' }); const id = n => s.nodes.find(x => x.title.startsWith(n)).id; return s.wires.some(w => w.from === id('Reverb') && w.to === id('Echo')) }), 'the wire')
  await page.getByLabel('Start', { exact: true }).click()
  await until(async () => (await live('Echo'))[1] > 0.3, 'the song reaches the echo')
  const out = await live('Output')
  t.ok(!out[3], 'The speaker says: ' + out[2])
  await t.sleep(1000)
  await t.shot('song')
  await page.getByLabel('Stop', { exact: true }).click()

  // big switches
  await t.tap('Layouts')
  await t.tap('Voice changer')
  await t.tap('Open')
  await page.locator('.node:not(.note)', { hasText: 'Robot' }).first().waitFor()
  await t.shot('voice-changer')
  await t.tap('Controls')
  await t.tap('Robot')
  await until(async () => (await live('Robot'))[5][0] === true, 'the switch')
  await t.shot('controls')

  // the camera, into a video with sound
  await t.tap('Layouts')
  await t.tap('Video with a clean voice')
  await t.tap('Open')
  await page.locator('.node:not(.note)', { hasText: 'Camera' }).first().waitFor()
  if (!t.device) return
  await page.getByLabel('Start', { exact: true }).click()
  await until(async () => { const l = await live('Camera'); if (l[3]) console.log(l[2]); return / fps/.test(l[2]) }, 'the camera', 60000)
  await page.locator('.picture img').waitFor()
  await page.evaluate(async () => { const s = await call('engine', { what: 'layout' }); await call('engine', { what: 'set', more: { id: s.nodes.find(n => n.type === 'recorder').id, setting: 0, value: true } }) })
  await t.sleep(6000)
  await t.shot('camera')
  await page.getByLabel('Stop', { exact: true }).click()
  await until(() => page.evaluate(async () => (await call('recordings')).some(r => r.kind === 'video' && r.size > 10000)), 'the video', 60000)
  await t.tap('Recordings')
  await page.locator('.row', { hasText: 'recording' }).first().click()
  await until(() => page.evaluate(() => document.querySelector('video').videoWidth > 0), 'the video plays')
  await t.shot('video')
}
