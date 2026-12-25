import { test } from 'node:test'
import assert from 'node:assert/strict'
import { from12, to12 } from '../src/lib/timeText.ts'

test('a 24-hour time is read on a 12-hour clock and back', () => {
  assert.deepEqual(to12('00:30'), { hour: 12, minute: 30, pm: false })
  assert.deepEqual(to12('11:00'), { hour: 11, minute: 0, pm: false })
  assert.deepEqual(to12('12:00'), { hour: 12, minute: 0, pm: true })
  assert.deepEqual(to12('23:59'), { hour: 11, minute: 59, pm: true })
  assert.equal(to12(''), null)
  assert.equal(to12('24:00'), null)
  assert.equal(from12(12, 30, false), '00:30')
  assert.equal(from12(11, 0, false), '11:00')
  assert.equal(from12(12, 0, true), '12:00')
  assert.equal(from12(1, 5, true), '13:05')
  for (let m = 0; m < 24 * 60; m++) {
    const t = `${String(Math.floor(m / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`
    const r = to12(t)!
    assert.equal(from12(r.hour, r.minute, r.pm), t)
  }
})
