import { describe, expect, it } from 'vitest';
import type { CatalogItem, Measure } from '../api/bffClient';
import { describeItem, getNewCatalogItems } from './catalogHelpers';

const each: Measure = { unit: 'Each', minimum: 1, step: 1 };
const item1: CatalogItem = { id: 'item-1', sku: 'SKU-100', name: 'Widget Pro', unitPrice: 29.99, measure: each, availability: 'Active', runOutRemaining: null, expectedBack: null, replacedBy: [] };
const item2: CatalogItem = { id: 'item-2', sku: 'SKU-200', name: 'Gadget Plus', unitPrice: 49.5, measure: each, availability: 'Active', runOutRemaining: null, expectedBack: null, replacedBy: [] };
const item3: CatalogItem = { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0, measure: each, availability: 'Active', runOutRemaining: null, expectedBack: null, replacedBy: [] };
const item4: CatalogItem = { id: 'item-4', sku: 'SKU-400', name: 'Starter Kit', unitPrice: 19.0, measure: each, availability: 'Active', runOutRemaining: null, expectedBack: null, replacedBy: [] };

describe('describeItem', () => {
  it('says that an item is ending, or how much is left, only when it is so', () => {
    expect(describeItem(item1)).toBe('Widget Pro');
    expect(describeItem({ ...item1, availability: 'Discontinuing' })).toBe('Widget Pro (Being discontinued)');
    expect(
      describeItem({ ...item1, availability: 'RunOut', runOutRemaining: 2.5, measure: { ...each, unit: 'Kilogram' } })
    ).toBe('Widget Pro (Limited stock, no restock — not guaranteed until confirmed by head office. About 2.5 kg left)');
  });

  it('names what replaces an item that is ending or running out, and never for an active one', () => {
    const replacedBy = ['Widget Max', 'Widget Air', 'Widget Mini'];
    expect(describeItem({ ...item1, replacedBy })).toBe('Widget Pro');
    expect(describeItem({ ...item1, availability: 'Discontinuing', replacedBy: ['Widget Max'] })).toBe(
      'Widget Pro (Being discontinued — replaced by Widget Max)'
    );
    expect(describeItem({ ...item1, availability: 'RunOut', runOutRemaining: 3, replacedBy })).toBe(
      'Widget Pro (Limited stock, no restock — not guaranteed until confirmed by head office. About 3 left. Replaced by Widget Max, Widget Air or Widget Mini)'
    );
  });

  it('says when an item that cannot be ordered now should be back, if that is known', () => {
    const item: CatalogItem = { ...item1, availability: 'TemporarilyUnavailable' };
    expect(describeItem(item)).toBe('Widget Pro (Temporarily out of stock)');
    expect(describeItem({ ...item, expectedBack: '2027-10-25' })).toBe('Widget Pro (Back in stock around 25 October)');
  });
});

describe('getNewCatalogItems', () => {
  it('filters out incoming items whose ids already exist while preserving order', () => {
    const result = getNewCatalogItems([item1, item2], [item2, item3, item1, item4]);
    expect(result).toEqual([item3, item4]);
  });

  it('returns all incoming items when existing list is empty', () => {
    expect(getNewCatalogItems([], [item1, item2])).toEqual([item1, item2]);
  });

  it('returns an empty array when all incoming items are duplicates or incoming is empty', () => {
    expect(getNewCatalogItems([item1, item2], [item1, item2])).toEqual([]);
    expect(getNewCatalogItems([item1, item2], [])).toEqual([]);
  });

  it('does not mutate the input arrays', () => {
    const existing = [item1];
    const incoming = [item1, item2];
    const result = getNewCatalogItems(existing, incoming);
    expect(existing).toEqual([item1]);
    expect(incoming).toEqual([item1, item2]);
    expect(result).toEqual([item2]);
  });
});
