import type { CatalogItem } from '../api/bffClient';
import { formatQuantity } from './measures';

/** The item's name, and what customers should know before they order it. */
export function describeItem(item: CatalogItem): string {
  const notice = getNotice(item);
  return notice === null ? item.name : `${item.name} (${notice})`;
}

export function isOrderable(item: CatalogItem): boolean {
  return item.availability !== 'TemporarilyUnavailable';
}

function getNotice({ availability, runOutRemaining, expectedBack, measure, replacedBy }: CatalogItem): string | null {
  if (availability === 'TemporarilyUnavailable')
    return expectedBack === null ? 'Temporarily out of stock' : `Back in stock around ${formatDay(expectedBack)}`;
  const replacements = joinNames(replacedBy);
  if (availability === 'Discontinuing')
    return replacements === '' ? 'Being discontinued' : `Being discontinued — replaced by ${replacements}`;
  if (availability !== 'RunOut') return null;

  const about = runOutRemaining === null ? '' : `. About ${formatQuantity(runOutRemaining, measure.unit)} left`;
  return `Limited stock, no restock — not guaranteed until confirmed by head office${about}${replacements === '' ? '' : `. Replaced by ${replacements}`}`;
}

/** Lists names that the reader can choose between, such as "A, B or C". */
function joinNames(names: readonly string[]): string {
  return names.length < 2 ? names.join() : `${names.slice(0, -1).join(', ')} or ${names[names.length - 1]}`;
}

/** The day is less than a year away, so it needs no year. */
function formatDay(day: string): string {
  return new Date(`${day}T00:00:00Z`).toLocaleDateString('en-GB', { day: 'numeric', month: 'long', timeZone: 'UTC' });
}

export function getNewCatalogItems(
  existing: readonly CatalogItem[],
  incoming: readonly CatalogItem[]
): CatalogItem[] {
  const existingIds = new Set(existing.map((item) => item.id));
  return incoming.filter((item) => !existingIds.has(item.id));
}
