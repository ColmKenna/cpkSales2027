import { render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import type { CatalogItem } from '../api/bffClient';
import { OrderForm } from './OrderForm';

it('shows an item that is temporarily unavailable but starts with one that can be ordered', () => {
  const item: CatalogItem = {
    id: 'item-1',
    sku: 'SKU-100',
    name: 'Widget Pro',
    unitPrice: 29.99,
    measure: { unit: 'Each', minimum: 1, step: 1 },
    availability: 'TemporarilyUnavailable',
    runOutRemaining: null,
    expectedBack: '2027-10-25',
    replacedBy: []
  };
  const other: CatalogItem = { ...item, id: 'item-2', name: 'Gadget Plus', availability: 'Active', expectedBack: null };

  render(<OrderForm catalog={[item, other]} onOrderCreated={vi.fn()} onError={vi.fn()} onStatus={vi.fn()} />);

  const away = screen.getByRole<HTMLOptionElement>('option', { name: /Back in stock around 25 October/ });
  expect(away.disabled).toBe(true);
  expect(screen.getByRole<HTMLSelectElement>('combobox').value).toBe('item-2');
});
