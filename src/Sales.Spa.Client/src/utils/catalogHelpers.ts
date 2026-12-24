import type { CatalogItem } from '../api/bffClient';

/** The item's name, and what customers should know before they order it. */
export function describeItem({ name, availability }: CatalogItem): string {
  return availability === 'Discontinuing' ? `${name} (Being discontinued)` : name;
}

export function getNewCatalogItems(
  existing: readonly CatalogItem[],
  incoming: readonly CatalogItem[]
): CatalogItem[] {
  const existingIds = new Set(existing.map((item) => item.id));
  return incoming.filter((item) => !existingIds.has(item.id));
}
