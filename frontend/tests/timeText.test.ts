import { test } from 'node:test'
import assert from 'node:assert/strict'
import { fullTime, timeText } from '../src/lib/timeText.ts'

test('a time is read as it is typed, in 24 hours', () => {
  assert.equal(timeText('1100'), '11:00')
  assert.equal(timeText('٢٣٣٠'), '23:30')
  assert.equal(timeText('9:5'), '9:5')
  assert.equal(timeText('11:0x'), '11:0')
})

test('it is completed when the field is left', () => {
  assert.equal(fullTime(''), '')
  assert.equal(fullTime('8'), '08:00')
  assert.equal(fullTime('9:5'), '09:05')
  assert.equal(fullTime(timeText('930')), '09:30')
  assert.equal(fullTime('11:00'), '11:00')
})
