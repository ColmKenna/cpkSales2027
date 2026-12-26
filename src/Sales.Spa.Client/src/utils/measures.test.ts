import { describe, expect, it } from 'vitest';
import type { Measure } from '../api/bffClient';
import { describeRule, fitsMeasure, formatQuantity, formatUnitLabel, formatUnitPrice } from './measures';

const each: Measure = { unit: 'Each', minimum: 1, step: 1 };
const tea: Measure = { unit: 'Kilogram', minimum: 1, step: 0.5 };

describe('measures', () => {
  it('names the unit of prices, quantities and rules', () => {
    expect(formatUnitLabel('Each')).toBeNull();
    expect(formatUnitLabel('Kilogram')).toBe('kg');
    expect(formatUnitLabel('Litre')).toBe('litres');
    expect(formatUnitLabel('Metre')).toBe('metres');
    expect(formatUnitPrice(12, 'Each')).toBe('$12.00');
    expect(formatUnitPrice(4.8, 'Kilogram')).toBe('$4.80 per kg');
    expect(formatQuantity(3, 'Each')).toBe('3');
    expect(formatQuantity(2.5, 'Litre')).toBe('2.5 litres');
    expect(formatQuantity(1, 'Metre')).toBe('1 metre');
    expect(describeRule(each)).toBe('in whole numbers');
    expect(describeRule(tea)).toBe('from 1 kg, in steps of 0.5 kg');
  });

  it('accepts the minimum and whole steps above it', () => {
    expect([0.5, 1, 1.2, 1.5, 2].map((quantity) => fitsMeasure(quantity, tea))).toEqual([
      false,
      true,
      false,
      true,
      true
    ]);
    // 0.3 - 0.1 is not exactly 0.2 in binary fractions.
    expect(fitsMeasure(0.3, { unit: 'Litre', minimum: 0.1, step: 0.1 })).toBe(true);
  });
});
