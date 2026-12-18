import { describe, expect, it } from 'vitest'
import { inviteDestination, label, localDay, money } from './format'

describe('rental presentation', () => {
  it('formats the calendar day without converting through UTC', () => {
    expect(localDay(new Date(2026, 11, 17, 23, 45))).toBe('2026-12-17')
  })

  it('formats fractional rubles and translates archived state', () => {
    expect(money(399.50)).toContain('399,50')
    expect(label('Completed')).toBe('Завершена')
  })

  it('accepts only internal invitation redirects', () => {
    const invite = '/invite/' + 'a'.repeat(64)
    expect(inviteDestination(invite)).toBe(invite)
    expect(inviteDestination('//external.example')).toBe('/dashboard')
    expect(inviteDestination('/invite/invalid')).toBe('/dashboard')
  })
})
