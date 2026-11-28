import { describe, expect, it } from 'vitest';

import { needsThreadDataset } from '../src/thread/commissioningGate.js';

const THREAD = { threadNetworkInterface: true };
const WIFI = { wiFiNetworkInterface: true };
const ETHERNET = { ethernetNetworkInterface: true };

describe('must a BLE commissioning stop for want of a Thread dataset', () => {
  it('stops a Thread-only device when no dataset is offered', () => {
    expect(needsThreadDataset([THREAD], [false], false)).toBe(true);
  });

  it('lets a Thread-only device through when a dataset is offered', () => {
    expect(needsThreadDataset([THREAD], [false], true)).toBe(false);
  });

  it('lets a Wi-Fi + Thread device through, so Wi-Fi credentials or the stack decide', () => {
    expect(needsThreadDataset([{ ...THREAD, ...WIFI }], [false], false)).toBe(false);
  });

  it('lets a device with Ethernet through', () => {
    expect(needsThreadDataset([THREAD, ETHERNET], [false], false)).toBe(false);
  });

  it('lets a device already on a network through', () => {
    expect(needsThreadDataset([THREAD], [true], false)).toBe(false);
  });

  it('lets a device reporting no network interface through, as matter.js treats it as Ethernet', () => {
    expect(needsThreadDataset([], [], false)).toBe(false);
  });

  it('lets a Wi-Fi-only device through', () => {
    expect(needsThreadDataset([WIFI], [false], false)).toBe(false);
  });
});
