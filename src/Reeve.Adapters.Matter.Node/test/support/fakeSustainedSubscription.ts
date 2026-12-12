export interface FakeSustainedSubscription {
  subscriptionId: number;
  maxInterval: number;
  readonly active: { value: boolean; on(observer: (active: boolean) => void): void };
  readonly done: Promise<void>;
  readonly closed: () => boolean;
  close(): void;
  goLive(subscriptionId: number): void;
  goLost(): void;
}

export function fakeSustainedSubscription(
  subscriptionId: number,
  maxInterval: number,
  options: { live?: boolean } = {},
): FakeSustainedSubscription {
  const observers: ((active: boolean) => void)[] = [];
  let closed = false;
  const subscription: FakeSustainedSubscription = {
    subscriptionId,
    maxInterval,
    active: {
      value: options.live ?? true,
      on: observer => {
        observers.push(observer);
      },
    },
    done: Promise.resolve(),
    closed: () => closed,
    close: () => {
      closed = true;
    },
    goLive: id => {
      subscription.subscriptionId = id;
      subscription.active.value = true;
      for (const observer of observers) observer(true);
    },
    goLost: () => {
      subscription.active.value = false;
      for (const observer of observers) observer(false);
    },
  };
  return subscription;
}
