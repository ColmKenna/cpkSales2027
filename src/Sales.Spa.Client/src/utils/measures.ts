import type { Measure, UnitOfMeasure } from '../api/bffClient';

const unitNames: Record<Exclude<UnitOfMeasure, 'Each'>, { one: string; many: string }> = {
  Kilogram: { one: 'kg', many: 'kg' },
  Litre: { one: 'litre', many: 'litres' },
  Metre: { one: 'metre', many: 'metres' }
};

/** A unit label for field labels, such as "kg" or "litres", or null for an item sold as Each. */
export function formatUnitLabel(unit: UnitOfMeasure): string | null {
  return unit === 'Each' ? null : unitNames[unit].many;
}

/** A price with what it is for, such as "$4.80 per kg", or "$12.00" for an item sold as Each. */
export function formatUnitPrice(price: number, unit: UnitOfMeasure): string {
  const amount = `$${price.toFixed(2)}`;
  return unit === 'Each' ? amount : `${amount} per ${unitNames[unit].one}`;
}

/** A quantity with its unit, such as "2.5 kg", or "3" for an item sold as Each. */
export function formatQuantity(quantity: number, unit: UnitOfMeasure): string {
  if (unit === 'Each') return String(quantity);
  return `${quantity} ${quantity === 1 ? unitNames[unit].one : unitNames[unit].many}`;
}

/** Which quantities can be ordered, such as "from 1 kg, in steps of 0.5 kg". */
export function describeRule({ unit, minimum, step }: Measure): string {
  return unit === 'Each'
    ? 'in whole numbers'
    : `from ${formatQuantity(minimum, unit)}, in steps of ${formatQuantity(step, unit)}`;
}

// The API keeps three decimal places. Whole thousandths avoid the rounding errors of binary fractions.
const toThousandths = (value: number) => Math.round(value * 1000);

/** Whether a quantity is the minimum, or any number of whole steps above it. */
export function fitsMeasure(quantity: number, { minimum, step }: Measure): boolean {
  const aboveMinimum = toThousandths(quantity) - toThousandths(minimum);
  return aboveMinimum >= 0 && aboveMinimum % toThousandths(step) === 0;
}
