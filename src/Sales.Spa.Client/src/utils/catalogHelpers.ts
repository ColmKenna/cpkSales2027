import type { CatalogItem } from '../api/bffClient';
import { formatQuantity } from './measures';

/** The item's name, and what customers should know before they order it. */
export function describeItem(item: CatalogItem): string {
  const notice = getNotice(item);
  return notice === null ? item.name : `${item.name} (${notice})`;
}

function getNotice({ availability, runOutRemaining, measure }: CatalogItem): string | null {
  if (availability === 'Discontinuing') return 'Being discontinued';
  if (availability !== 'RunOut') return null;

  const about = runOutRemaining === null ? '' : `. About ${formatQuantity(runOutRemaining, measure.unit)} left`;
  return `Limited stock, no restock — not guaranteed until confirmed by head office${about}`;
}

export function getNewCatalogItems(
  existing: readonly CatalogItem[],
  incoming: readonly CatalogItem[]
): CatalogItem[] {
  const existingIds = new Set(existing.map((item) => item.id));
  return incoming.filter((item) => !existingIds.has(item.id));
}
