/**
 * How many BLE advertisers the radios and scanners remember. Advertisers are heard over the air, so anyone in radio
 * range can make up new addresses as fast as they like; a real home has a few dozen Matter devices waiting to be
 * commissioned at most.
 */
export const MAX_REMEMBERED_ADVERTISERS = 1024;

/**
 * Records `key` as the most recently heard entry of an insertion-ordered map, and drops the entries heard longest ago
 * once the map holds more than `limit`. A peripheral that keeps advertising keeps moving to the end, so only the
 * stale ones are forgotten.
 */
export function rememberRecent<K, V>(map: Map<K, V>, key: K, value: V, limit = MAX_REMEMBERED_ADVERTISERS): void {
  map.delete(key);
  map.set(key, value);
  trimOldest(map, limit);
}

/** The {@link rememberRecent} of a set. */
export function rememberRecentKey<K>(set: Set<K>, key: K, limit = MAX_REMEMBERED_ADVERTISERS): void {
  set.delete(key);
  set.add(key);
  trimOldest(set, limit);
}

function trimOldest<K>(collection: Map<K, unknown> | Set<K>, limit: number): void {
  while (collection.size > limit) {
    const oldest = collection.keys().next();
    if (oldest.done === true) return;
    collection.delete(oldest.value);
  }
}
