import { mkdir, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import {
  WorkloadSessionClient,
  WsWorkloadClientTransportFactory,
  applyTrustedCaCertificates,
  CaCertificateError,
} from '@reeve-iot/workload-client';

import {
  BootstrapEnvVars,
  ConfigError,
  loadConfig,
  normalizeCredential,
  type AdapterConfig,
} from './config.js';
import type { InboundPostureReconciler } from './matter/inboundSessions.js';
import { buildBleProxyLinkStatusPayload } from './protocol/bleProxyLinkStatusPayload.js';
import { MATTER_COMMAND_KINDS, MatterCommandKind, MatterDataKind } from './protocol/matterSessionFrames.js';
import { ADAPTER_PROTOCOL } from './protocol/sessionProtocolRange.js';
import { LongCommandDispatcher } from './session/LongCommandDispatcher.js';
import { CapturingTransportFactory, chainInterceptors } from './session/MatterSessionTransport.js';
import { MatterSessionOwner } from './session/MatterSessionOwner.js';
import { createClusterInvokeHandler } from './session/handlers/clusterInvoke.js';
import { createClusterReadHandler } from './session/handlers/clusterRead.js';
import { SubscriptionRegistry, createClusterSubscribeHandler } from './session/handlers/clusterSubscribe.js';
import {
  createCommissionByAddressHandler,
  createCommissionHandler,
  createDecommissionHandler,
  createDiscoverHandler,
} from './session/handlers/commissioning.js';
import { createFabricResetHandler } from './session/handlers/fabric.js';
import { createCameraEndSessionHandler } from './session/handlers/cameraEndSession.js';
import { createCameraProvideIceCandidatesHandler } from './session/handlers/cameraIceCandidates.js';
import { createCameraProvideOfferHandler } from './session/handlers/cameraProvideOffer.js';
import { createOpenCommissioningWindowHandler } from './session/handlers/openCommissioningWindow.js';
import { createRevokeCommissioningWindowHandler } from './session/handlers/revokeCommissioningWindow.js';
import {
  createThreadDatasetHandler,
} from './session/handlers/threadDataset.js';
import { createSetThreadNetworkHandler } from './session/handlers/setThreadNetwork.js';
import { createReadSharedThreadDatasetHandler } from './session/handlers/readSharedThreadDataset.js';
import { createListSharingCodeOffersHandler } from './session/handlers/listSharingCodeOffers.js';
import { createVendorSchemaLoadHandler } from './session/handlers/vendorSchemaLoad.js';
import {
  createOtaAvailableHandler,
  createOtaCancelHandler,
  createOtaCheckHandler,
  defaultProbes,
  createOtaStartHandler,
  createOtaStatusHandler,
} from './session/handlers/ota.js';
import { createClusterWriteHandler } from './session/handlers/clusterWrite.js';
import { buildHealth, describeReadiness } from './session/health.js';
import { MatterKvRpc } from './storage/MatterKvRpc.js';
import type { Environment, ServerNode, StorageManager } from '@matter/main';

import type { MatterController } from './matter/MatterController.js';
import type { OtaFacade } from './matter/softwareUpdate.js';
import type { ReeveKvStore } from './storage/ReeveKvStorageDriver.js';
import { createBleChannelWitness } from './matter/bleChannelWitness.js';
import { hostInterfaces, resolveMdnsInterface, type HostInterfaces } from './matter/mdnsInterface.js';
import { readRouteDiagnostic, type RouteDiagnostic } from './thread/routeCheck.js';
import { cameraSignalling } from './matter/webrtcRequestor.js';
import { createBorderRouterBrowser, type BorderRouterBrowser } from './thread/borderRouterBrowser.js';
import { probeScopeOf } from './thread/borderRouterProbe.js';
import { toThreadStatusPayload } from './thread/threadHeartbeat.js';
import { createThreadSource, type ThreadSource } from './thread/threadSource.js';
import { listSharingOffers, readSharedDataset, runEpskc, sharingScopeOf, stopEpskcHelpers, type SharedDatasetDeps } from './thread/sharedDatasetRead.js';
import type { SharingCodeSource } from './matter/sharingCodeSource.js';
import type { BleRadioKind } from './matter/ble.js';
import { bleOnlyFault, type RadioSnapshot } from './ble/radioFault.js';
import { logLine } from './logLine.js';
import { createCommandLogHooks } from './commandLogging.js';
import { getHeapStatistics } from 'node:v8';
import { closeControllerStorage, startControllerNode } from './matter/controllerLifecycle.js';

export function adapterStartupDiagnostics(
  heapSizeLimitBytes = getHeapStatistics().heap_size_limit,
  execArgv: readonly string[] = process.execArgv,
): { heapSizeLimitMiB: number; heapFlag: string } {
  const heapFlag = execArgv.find(argument => argument.startsWith('--max-old-space-size')) ?? 'none';
  return { heapSizeLimitMiB: Math.round(heapSizeLimitBytes / 1048576), heapFlag };
}

const SHUTDOWN_FLUSH_BUDGET_MS = 5_000;

const INBOUND_POSTURE_RESTART_GRACE_MS = 2_000;

const STORAGE_RETRY_INTERVAL_MS = 10_000;

function log(level: 'debug' | 'info' | 'warn' | 'error', message: string, fields: Record<string, unknown> = {}): void {
  const line = logLine(level, message, fields);
  if (level === 'error') console.error(line);
  else console.log(line);
}

export interface RunHandle {
  readonly client: WorkloadSessionClient;
  readonly owner: MatterSessionOwner;
  emitData(payload: unknown, dataKind: string): Promise<boolean>;
  readonly store: ReeveKvStore | undefined;
  readonly storageReady: Promise<void>;
  stop(): Promise<void>;
}

export interface RunHooks {
  readonly onStorageFatal?: (error: Error) => void;
  readonly onInboundPostureChanged?: (posture: { readonly accepting: boolean }) => void;
  readonly threadSource?: ThreadSource;
  readonly listInterfaces?: () => HostInterfaces;
  readonly runEpskc?: SharedDatasetDeps['run'];
}

export function run(config: AdapterConfig, hooks: RunHooks = {}): RunHandle {
  const mdnsNetworkInterface = resolveMdnsInterface(config.mdns, hooks.listInterfaces ?? hostInterfaces).interface;
  const threadSource =
    hooks.threadSource ??
    createThreadSource(config.thread.source, { log });

  const startedAtUtc = new Date().toISOString();

  const subscriptions = new SubscriptionRegistry();

  const owner = new MatterSessionOwner({
    ...createCommandLogHooks(config.matterLogLevel, log),
    onHandlerFault: (kind, error) =>
      log('error', 'command handler faulted', { kind, error: String(error) }),
  });

  owner.register(MatterCommandKind.ClusterRead, createClusterReadHandler(() => controller, log));
  owner.register(MatterCommandKind.ClusterWrite, createClusterWriteHandler(() => controller));
  owner.register(MatterCommandKind.ClusterInvoke, createClusterInvokeHandler(() => controller));
  owner.register(
    MatterCommandKind.ClusterSubscribe,
    createClusterSubscribeHandler(
      {
        getController: () => controller,
        emitData: (payload, dataKind) => transportFactory.sendData(payload, dataKind),
        log,
      },
      subscriptions,
    ),
  );
  owner.register(MatterCommandKind.Discover, createDiscoverHandler(() => controller));
  const bleChannelWitness = createBleChannelWitness();
  const persistStore = async (): Promise<void> => {
    await store?.flush();
    const fatal = store?.fatalError;
    if (fatal !== undefined) throw fatal;
  };
  owner.register(
    MatterCommandKind.Commission,
    createCommissionHandler(() => controller, {
      readThreadDataset: () => threadSource.readDataset(),
      log,
      bleChannelWitness: () => (bleRadio === undefined ? undefined : bleChannelWitness),
      bleRadioKind: () => bleRadio,
      bleOnlyFault: () => bleOnlyFault(() => readBleRadioSnapshot?.()),
      persist: persistStore,
    }),
  );
  owner.register(MatterCommandKind.CommissionByAddress, createCommissionByAddressHandler(() => controller, persistStore));
  owner.register(MatterCommandKind.Decommission, createDecommissionHandler(() => controller));
  owner.register(MatterCommandKind.FabricReset, createFabricResetHandler(() => controller));
  owner.register(
    MatterCommandKind.OpenCommissioningWindow,
    createOpenCommissioningWindowHandler(() => controller),
  );
  owner.register(
    MatterCommandKind.RevokeCommissioningWindow,
    createRevokeCommissioningWindowHandler(() => controller),
  );
  owner.register(
    MatterCommandKind.CameraProvideOffer,
    createCameraProvideOfferHandler(() => controller, cameraSignalling),
  );
  owner.register(
    MatterCommandKind.CameraProvideIceCandidates,
    createCameraProvideIceCandidatesHandler(() => controller),
  );
  owner.register(MatterCommandKind.CameraEndSession, createCameraEndSessionHandler(() => controller));
  owner.register(MatterCommandKind.GetThreadDataset, createThreadDatasetHandler(threadSource));
  owner.register(MatterCommandKind.SetThreadNetwork, createSetThreadNetworkHandler(threadSource, requestThreadStatusRefresh));
  const sharingDeps = (): Pick<SharedDatasetDeps, 'discover' | 'scope' | 'log'> => ({
    discover: async () =>
      sharingOffers === undefined ? [] : (await import('./matter/sharingCodeSource.js')).discoverOffers(sharingOffers),
    scope: () => sharingScopeOf((hooks.listInterfaces ?? hostInterfaces)(), mdnsNetworkInterface),
    log,
  });
  owner.register(
    MatterCommandKind.ReadSharedThreadDataset,
    createReadSharedThreadDatasetHandler(request =>
      readSharedDataset({ ...sharingDeps(), run: hooks.runEpskc ?? ((endpoint, code, signal) => runEpskc(endpoint, code, signal === undefined ? {} : { signal })) }, request)),
  );
  owner.register(MatterCommandKind.ListSharingCodeOffers, createListSharingCodeOffersHandler(() => listSharingOffers(sharingDeps())));
  owner.register(MatterCommandKind.OtaAvailable, createOtaAvailableHandler(() => otaProvider));
  owner.register(
    MatterCommandKind.OtaCheck,
    createOtaCheckHandler(() => otaProvider, defaultProbes(() => blobRoot)),
  );
  owner.register(MatterCommandKind.OtaStart, createOtaStartHandler(() => otaProvider));
  owner.register(MatterCommandKind.OtaStatus, createOtaStatusHandler(() => otaProvider));
  owner.register(MatterCommandKind.OtaCancel, createOtaCancelHandler(() => otaProvider));
  owner.register(MatterCommandKind.VendorSchemaLoad, createVendorSchemaLoadHandler(log));

  const readToken = (): string =>
    normalizeCredential(process.env[BootstrapEnvVars.WorkloadToken]) ?? config.workloadToken;

  const transportFactory = new CapturingTransportFactory(
    new WsWorkloadClientTransportFactory(config.gatewayUrl, readToken),
    error => log('warn', 'custom-dataKind emit faulted; the client will reconnect', { error: String(error) }),
  );

  const kvRpc = new MatterKvRpc({
    sendRequest: payload => transportFactory.sendData(payload, MatterDataKind.KvRequest),
    timeoutMs: config.kvRequestTimeoutMs,
    log,
  });
  transportFactory.setInboundInterceptor(chainInterceptors(kvRpc, new LongCommandDispatcher(owner, undefined, log)));

  let storageFatal: Error | undefined;
  let storageLastError: string | undefined;
  let store: ReeveKvStore | undefined;
  let controllerNode: ServerNode | undefined;
  let bleRadio: BleRadioKind | undefined;
  let readBleRadioSnapshot: (() => RadioSnapshot | undefined) | undefined;
  let bleEnvironment: Environment | undefined;
  let latestBleProxyStatus: { isConnected: boolean; errorReason?: string; timestamp: string } | undefined;
  let controller: MatterController | undefined;
  let borderRouters: BorderRouterBrowser | undefined;
  let sharingOffers: SharingCodeSource | undefined;
  let otaProvider: OtaFacade | undefined;
  let blobRoot = config.storagePath;
  let stopIcdWatch: (() => void) | undefined;
  let inboundPosture: InboundPostureReconciler | undefined;
  let fabricIdentity: { globalId: string; fabrics: number } | undefined;
  let fabricIdentityRefreshing = false;

  let storageReadyResolve: () => void = () => {};
  const storageReady = new Promise<void>(resolve => (storageReadyResolve = resolve));
  let storageBootstrapped = false;
  let storageRetryTimer: NodeJS.Timeout | undefined;
  let bootstrapInFlight: Promise<void> | undefined;
  let bootstrapEnvironment: Environment | undefined;
  let bootstrapNode: ServerNode | undefined;
  let bootstrapStorageManager: StorageManager | undefined;
  let controllerStorageManager: StorageManager | undefined;
  let eventMarkStore: { close?(): Promise<void> } | undefined;
  let shuttingDown = false;
  let storagePermanentError: string | undefined;

  function clearStorageRetry(): void {
    if (storageRetryTimer !== undefined) {
      clearInterval(storageRetryTimer);
      storageRetryTimer = undefined;
    }
  }

  async function closeBootstrapEnvironment(environment: Environment): Promise<void> {
    try {
      const { closeMatterEnvironment } = await import('./matter/environment.js');
      await closeMatterEnvironment(environment);
    } catch (error) {
      log('warn', 'failed bootstrap storage environment would not close', { error: String(error) });
    }
  }

  async function bootstrapStorage(): Promise<void> {
    if (
      storageBootstrapped ||
      storageFatal !== undefined ||
      shuttingDown ||
      storagePermanentError !== undefined
    ) {
      return;
    }
    if (bootstrapInFlight !== undefined) {
      return bootstrapInFlight;
    }
    bootstrapInFlight = bootstrapStorageOnce().finally(() => {
      bootstrapInFlight = undefined;
    });
    return bootstrapInFlight;
  }

  async function openBootstrapStorage(): Promise<{
    matterEnvironment: Environment;
    storageManager: StorageManager;
    kvStore: ReeveKvStore;
  }> {
    const [{ ReeveKvStore }, { createMatterEnvironment, ensureDclCertificateService, openMatterStorage }] = await Promise.all([
      import('./storage/ReeveKvStorageDriver.js'),
      import('./matter/environment.js'),
    ]);

    store ??= new ReeveKvStore({
      rpc: kvRpc,
      log,
      onFatal: error => {
        storageFatal = error;
        publishHealth();
        hooks.onStorageFatal?.(error);
      },
    });
    const kvStore = store;

    blobRoot = await usableBlobRoot(config.storagePath, log);

    const matterEnvironment = createMatterEnvironment({
      store: kvStore,
      storagePath: blobRoot,
      attestationMode: config.attestationMode,
      logLevel: config.matterLogLevel,
      ...(mdnsNetworkInterface === undefined ? {} : { mdnsNetworkInterface }),
      log: (level, message, fields) => {
        bleChannelWitness.observe(message);
        log(level, message, fields);
      },
    });
    bootstrapEnvironment = matterEnvironment;

    const storageManager = await openMatterStorage(matterEnvironment);
    bootstrapStorageManager = storageManager;
    ensureDclCertificateService({ store: kvStore, storagePath: blobRoot, attestationMode: config.attestationMode, log });
    return { matterEnvironment, storageManager, kvStore };
  }

  async function replaceBleCentral(
    ble: typeof import('./matter/ble.js'),
    matterEnvironment: Environment,
  ): Promise<BleRadioKind | undefined> {
    await ble.closeBleCentral(bleEnvironment).catch((error: unknown) =>
      log('warn', 'the previous BLE central would not close; the retry may find the proxy busy', {
        error: String(error),
      }),
    );
    bleEnvironment = matterEnvironment;
    return ble.installBleCentral({
      environment: matterEnvironment,
      radio: config.bleRadio,
      log,
      reportProxyStatus: status => {
        latestBleProxyStatus = buildBleProxyLinkStatusPayload(status, new Date().toISOString());
        void transportFactory.sendData(latestBleProxyStatus, MatterDataKind.BleProxyLinkStatus);
      },
    });
  }

  async function abandonBootstrapForShutdown(
    ble: typeof import('./matter/ble.js'),
    matterEnvironment: Environment,
    storageManager: StorageManager,
  ): Promise<void> {
    await ble.closeBleCentral(matterEnvironment).catch((error: unknown) =>
      log('warn', 'the BLE central installed during shutdown would not close', { error: String(error) }),
    );
    await Promise.resolve(storageManager.close()).catch(() => undefined);
    bootstrapStorageManager = undefined;
    bootstrapEnvironment = undefined;
    await closeBootstrapEnvironment(matterEnvironment);
  }

  async function installOtaProviderOrDisable(node: ServerNode): Promise<void> {
    const { installOtaProvider } = await import('./matter/softwareUpdate.js');
    try {
      otaProvider = await installOtaProvider({
        node,
        checkPolicy: config.softwareUpdateCheck,
        log,
      });
    } catch (error) {
      otaProvider = undefined;
      log('warn', 'the OTA provider could not be installed; firmware updates are unavailable', {
        storagePath: blobRoot,
        error: String(error),
      });
    }
  }

  async function installCameraCallbackEndpoint(node: ServerNode): Promise<void> {
    try {
      const { installWebRtcRequestor, orderedSink } = await import('./matter/webrtcRequestor.js');
      await installWebRtcRequestor({
        node,
        log,
        onSignal: orderedSink(
          async signal => {
            await transportFactory.sendData(signal, MatterDataKind.CameraSignal);
          },
          error =>
            log('warn', 'a camera signal could not be forwarded to the plugin', {
              error: String(error),
            }),
        ),
      });
    } catch (error) {
      log('warn', 'the camera callback endpoint could not be installed; live view is unavailable', {
        error: String(error),
      });
    }
  }

  async function startPreparedNode(
    matterEnvironment: Environment,
    storageManager: StorageManager,
    bleCentral: BleRadioKind | undefined,
  ) {
    const [
      {
        assertControllerIdentity,
        createControllerNode,
        narrowStoredPeerSubscriptions,
        readControllerFabrics,
        summariseFabrics,
      },
      { createMatterController },
      { createReadPayloadCapture },
    ] = await Promise.all([
      import('./matter/controllerNode.js'),
      import('./matter/MatterController.js'),
      import('./matter/readPayloadCapture.js'),
    ]);
    const { createEventMarkStore } = await import('./matter/eventMarks.js');
    const eventMarks = await createEventMarkStore(storageManager, log);
    eventMarkStore = eventMarks;
    const { recallInboundSessions, rememberInboundSessions, installInboundPostureReconciler } =
      await import('./matter/inboundSessions.js');
    const { WebRtcTransportProviderClient } = await import(
      '@matter/node/behaviors/web-rtc-transport-provider'
    );
    const acceptsInboundSessions = await recallInboundSessions(storageManager, log);
    const node = await createControllerNode({
      environment: matterEnvironment,
      port: config.controllerPort,
      ble: bleCentral !== undefined,
      acceptsInboundSessions,
      log,
    });
    bootstrapNode = node;
    await installOtaProviderOrDisable(node);
    if (acceptsInboundSessions) await installCameraCallbackEndpoint(node);

    await startControllerNode(node, narrowStoredPeerSubscriptions);
    return {
      node,
      eventMarks,
      acceptsInboundSessions,
      assertControllerIdentity,
      createMatterController,
      createReadPayloadCapture,
      readControllerFabrics,
      summariseFabrics,
      rememberInboundSessions,
      installInboundPostureReconciler,
      WebRtcTransportProviderClient,
    };
  }

  function forwardIcdCheckIn(
    buildIcdCheckinPayload: typeof import('./protocol/icdCheckinPayload.js').buildIcdCheckinPayload,
    checkIn: Omit<Parameters<typeof buildIcdCheckinPayload>[0], 'subscriptionReestablishing'>,
  ): void {
    void transportFactory
      .sendData(
        buildIcdCheckinPayload(
          { ...checkIn, subscriptionReestablishing: subscriptions.isReestablishing(checkIn.nodeId) },
          new Date().toISOString(),
        ),
        MatterDataKind.IcdCheckin,
      )
      .then(delivered => {
        if (!delivered) {
          log('warn', 'ICD check-in dropped: no live session', { nodeId: String(checkIn.nodeId) });
        }
      })
      .catch(error => log('warn', 'ICD check-in could not be emitted', { error: String(error) }));
  }

  async function unwindFailedControllerStart(node: ServerNode): Promise<void> {
    stopIcdWatch?.();
    stopIcdWatch = undefined;
    inboundPosture?.dispose();
    inboundPosture = undefined;
    borderRouters?.close();
    borderRouters = undefined;
    await controller?.releasePeers();
    controllerNode = undefined;
    controller = undefined;
    otaProvider = undefined;
    await node.close().catch(() => undefined);
    bootstrapNode = undefined;
  }

  async function connectController(
    started: Awaited<ReturnType<typeof startPreparedNode>>,
    matterEnvironment: Environment,
    storageManager: StorageManager,
    ble: typeof import('./matter/ble.js'),
    bleCentral: BleRadioKind | undefined,
  ): Promise<MatterController> {
    const { node, eventMarks, acceptsInboundSessions } = started;
    try {
      await startBorderRouterBrowser(matterEnvironment);
      const fabrics = await started.readControllerFabrics(node);
      started.assertControllerIdentity(fabrics, log);
      fabricIdentity = started.summariseFabrics(fabrics);

      inboundPosture = await started.installInboundPostureReconciler({
        peers: node.peers,
        client: started.WebRtcTransportProviderClient,
        accepting: acceptsInboundSessions,
        remember: accepting =>
          started.rememberInboundSessions(storageManager, accepting, async () => {
            await store?.flush();
          }, log),
        onChanged: accepting => hooks.onInboundPostureChanged?.({ accepting }),
        log,
      });

      controllerNode = node;
      controller = started.createMatterController(
        {
          node,
          log,
          attestationMode: config.attestationMode,
          eventMarks,
          readPayloadCapture: started.createReadPayloadCapture({ enabled: config.captureReadPayloads }),
          ...(bleCentral === undefined ? {} : { stopBleScan: () => ble.stopBleScan(matterEnvironment) }),
          onFabricChanged: () => inboundPosture?.fabricChanged() ?? Promise.resolve(),
        },
        subscriptions,
      );

      const { buildIcdCheckinPayload } = await import('./protocol/icdCheckinPayload.js');
      stopIcdWatch = controller.watchIcdCheckIns(checkIn => forwardIcdCheckIn(buildIcdCheckinPayload, checkIn));
      return controller;
    } catch (error) {
      await unwindFailedControllerStart(node);
      throw error;
    }
  }

  async function closeFailedBootstrapBle(failedEnvironment: Environment): Promise<void> {
    try {
      const { closeBleCentral } = await import('./matter/ble.js');
      await closeBleCentral(failedEnvironment);
    } catch (closeError) {
      log('warn', 'failed bootstrap BLE central would not close', { error: String(closeError) });
    }
    if (bleEnvironment === failedEnvironment) {
      bleEnvironment = undefined;
      bleRadio = undefined;
      readBleRadioSnapshot = undefined;
    }
    if (borderRouters !== undefined) {
      borderRouters.close();
      borderRouters = undefined;
    }
    await closeBootstrapEnvironment(failedEnvironment);
  }

  async function releaseFailedBootstrap(): Promise<void> {
    const failedEnvironment = bootstrapEnvironment;
    const failedNode = bootstrapNode;
    const failedStorageManager = bootstrapStorageManager;
    bootstrapEnvironment = undefined;
    bootstrapNode = undefined;
    bootstrapStorageManager = undefined;
    if (failedNode !== undefined) await failedNode.close().catch(() => undefined);
    await eventMarkStore?.close?.().catch(() => undefined);
    eventMarkStore = undefined;
    if (failedStorageManager !== undefined) await Promise.resolve(failedStorageManager.close()).catch(() => undefined);
    if (failedEnvironment !== undefined) await closeFailedBootstrapBle(failedEnvironment);
  }

  function retryStorageBootstrap(): void {
    if (storageBootstrapped || storageFatal !== undefined) {
      clearStorageRetry();
      return;
    }
    void bootstrapStorage();
  }

  async function handleBootstrapFailure(error: unknown): Promise<void> {
    await releaseFailedBootstrap();
    storageLastError = error instanceof Error ? error.message : String(error);
    log('warn', 'matter storage bootstrap failed; retrying', { error: String(error) });

    if (error instanceof Error && error.name === 'ControllerIdentityError') {
      storagePermanentError = error.message;
      clearStorageRetry();
    }

    if (storagePermanentError === undefined && !shuttingDown && storageRetryTimer === undefined) {
      storageRetryTimer = setInterval(retryStorageBootstrap, STORAGE_RETRY_INTERVAL_MS);
      storageRetryTimer.unref();
    }
  }

  async function bootstrapStorageOnce(): Promise<void> {
    try {
      const { matterEnvironment, storageManager, kvStore } = await openBootstrapStorage();

      const ble = await import('./matter/ble.js');
      const bleCentral = await replaceBleCentral(ble, matterEnvironment);
      if (shuttingDown) {
        await abandonBootstrapForShutdown(ble, matterEnvironment, storageManager);
        return;
      }
      bleRadio = bleCentral;
      readBleRadioSnapshot = () => ble.bleRadioSnapshot(matterEnvironment, bleCentral);

      const started = await startPreparedNode(matterEnvironment, storageManager, bleCentral);
      const readyController = await connectController(started, matterEnvironment, storageManager, ble, bleCentral);

      storageBootstrapped = true;
      controllerStorageManager = storageManager;
      bootstrapStorageManager = undefined;
      bootstrapEnvironment = undefined;
      bootstrapNode = undefined;
      log('info', 'matter storage and controller ready', {
        generation: kvStore.currentGeneration,
        globalFabricId: fabricIdentity?.globalId ?? 'none',
        fabrics: fabricIdentity?.fabrics ?? 0,
        peers: readyController.peerCount(),
      });
      announceStarted();
    } catch (error) {
      await handleBootstrapFailure(error);
    } finally {
      storageReadyResolve();
      publishHealth();
    }
  }

  const client = new WorkloadSessionClient({
    gatewayUrl: config.gatewayUrl,
    token: config.workloadToken,
    instanceId: config.instanceId,
    appVersion: config.appVersion,
    specHash: config.specHash,
    protocol: ADAPTER_PROTOCOL,
    ...(config.apiSchema === undefined ? {} : { apiSchema: config.apiSchema }),
    owner,
    transportFactory,
    observer: {
      onSessionEstablished: () => log('info', 'session established'),
      onSnapshotSent: snapshot => {
        log('info', 'snapshot sent', { devices: snapshot.devices.length, states: snapshot.states.length });
        publishHealth();
        transportFactory.markEstablished();
        if (storageBootstrapped) announceStarted();
        publishThreadStatus();
        publishBleProxyStatus();
        void bootstrapStorage();
      },
      onConnectFailed: error => {
        transportFactory.markLost();
        kvRpc.failAllInFlight('the session could not be established');
        log('warn', 'connect failed', { error: String(error) });
      },
      onSessionFaulted: error => {
        transportFactory.markLost();
        kvRpc.failAllInFlight('the session faulted');
        log('warn', 'session faulted', { error: String(error) });
      },
      onReconnectScheduled: (attempt, delayMs) => log('info', 'reconnect scheduled', { attempt, delayMs }),
      onReauthRequested: reason => log('info', 'reauth requested', { reason }),
      onServerClose: reason => {
        transportFactory.markLost();
        kvRpc.failAllInFlight('the server closed the session');
        log('info', 'server closed the session', { reason });
      },
    },
  });

  function announceStarted(): void {
    void transportFactory
      .sendData(
        {
          processId: kvRpc.writerId,
          version: config.appVersion,
          startedAtUtc: startedAtUtc,
        },
        MatterDataKind.AdapterStarted,
      )
      .then(sent => {
        if (!sent) {
          log('info', 'the adapter-start announcement was not sent; it is sent with the next snapshot');
        }
      })
      .catch((error: unknown) => log('warn', 'the adapter-start announcement failed', {
        error: String(error),
      }));
  }

  function publishHealth(): void {
    const reason = describeReadiness({
      storageFatal: storageFatal?.message,
      storageBootstrapped,
      storageLastError,
      implementedKinds: owner.implementedKinds,
      allKinds: MATTER_COMMAND_KINDS,
    });

    void refreshFabricIdentity();

    const accepted = client.publishHealth(
      buildHealth({
        instanceId: config.instanceId,
        version: config.appVersion,
        status: reason === undefined ? 'Online' : 'Degraded',
        implementedKinds: owner.implementedKinds,
        ...(reason === undefined ? {} : { lastErrorMessage: reason }),
        ...(fabricIdentity === undefined || controller === undefined
          ? {}
          : { fabric: { ...fabricIdentity, peers: controller.peerCount() } }),
      }),
    );
    if (!accepted) {
      log('warn', 'health frame dropped (outbound queue full)');
    }
  }

  async function refreshFabricIdentity(): Promise<void> {
    if (
      fabricIdentityRefreshing ||
      shuttingDown ||
      controllerNode === undefined ||
      !storageBootstrapped
    ) {
      return;
    }
    fabricIdentityRefreshing = true;
    try {
      const { readControllerFabrics, summariseFabrics } = await import('./matter/controllerNode.js');
      fabricIdentity = summariseFabrics(await readControllerFabrics(controllerNode));
    } catch (error) {
      log('warn', 'fabric identity refresh failed; keeping the previous value', {
        error: String(error),
      });
    } finally {
      fabricIdentityRefreshing = false;
    }
  }

  async function startBorderRouterBrowser(environment: Environment): Promise<void> {
    borderRouters?.close();
    borderRouters = undefined;
    try {
      const [{ MdnsService }, { openMeshcopSource }, { openSharingCodeSource }] = await Promise.all([
        import('@matter/main/protocol'),
        import('./matter/meshcopSource.js'),
        import('./matter/sharingCodeSource.js'),
      ]);
      const names = environment.get(MdnsService).names;
      const browser = createBorderRouterBrowser({
        source: openMeshcopSource(names, log),
        probeScope: () => probeScopeOf((hooks.listInterfaces ?? hostInterfaces)(), mdnsNetworkInterface),
        log,
      });
      const offers = openSharingCodeSource(names, log);
      sharingOffers = offers;
      borderRouters = {
        snapshot: extendedPanId => browser.snapshot(extendedPanId),
        close() {
          browser.close();
          offers.close();
        },
      };
    } catch (error) {
      log('warn', 'border router browsing could not start; the list is unavailable', { error: String(error) });
    }
  }

  function borderRouterList(configuredExtendedPanId: string | undefined) {
    try {
      return borderRouters?.snapshot(configuredExtendedPanId);
    } catch (error) {
      log('warn', 'the border router list could not be read', { error: String(error) });
      return undefined;
    }
  }

  let threadStatusInFlight = false;
  let threadStatusRefreshPending = false;

  function publishThreadStatus(): void {
    if (shuttingDown || threadStatusInFlight) return;
    threadStatusInFlight = true;
    void threadSource
      .status()
      .then(heartbeat => {
        const list = borderRouterList(heartbeat.configuredExtendedPanId);
        const meshes = new Map<string, { extendedPanId: string; networkName?: string; prefix?: string; omrPrefixStatus?: 'missing' | 'malformed' | 'present'; routerAddresses: string[] }>();
        for (const router of list ?? []) {
          const key = router.extendedPanId.toLowerCase();
          const mesh = meshes.get(key) ?? { extendedPanId: router.extendedPanId, routerAddresses: [] };
          if (mesh.networkName === undefined && router.networkName !== undefined) mesh.networkName = router.networkName;
          if (mesh.prefix === undefined && router.omrPrefix !== undefined) mesh.prefix = router.omrPrefix;
          if (mesh.omrPrefixStatus === undefined || router.omrPrefixStatus === 'present') mesh.omrPrefixStatus = router.omrPrefixStatus;
          mesh.routerAddresses.push(...router.addresses.filter(address => address.includes(':')));
          meshes.set(key, mesh);
        }
        const routeMeshes = [...meshes.values()].map(mesh => ({ ...mesh, prefix: mesh.prefix ?? 'unknown' }));
        let routeDiagnostic: RouteDiagnostic;
        try {
          const hostIfaces = hooks.listInterfaces?.() ?? hostInterfaces();
          const interfaceNames = Object.entries(hostIfaces)
            .filter(([, entries]) => (entries ?? []).some(entry => !entry.internal && entry.family === 'IPv6'))
            .map(([name]) => name);
          routeDiagnostic = readRouteDiagnostic(mdnsNetworkInterface, interfaceNames, routeMeshes);
        } catch (error) {
          log('warn', 'thread route diagnostic unavailable', { error: String(error) });
          routeDiagnostic = {
            interfaces: [],
            meshes: routeMeshes.map(mesh => ({ ...mesh, routed: null, reason: 'route diagnostic unavailable' })),
          };
        }
        return transportFactory.sendData(
          toThreadStatusPayload(
            {
              ...heartbeat,
              ...(list === undefined ? {} : { borderRouters: list }),
              routeDiagnostic,
            },
            new Date().toISOString(),
          ),
          MatterDataKind.ThreadStatus,
        );
      })
      .then(delivered => {
        if (!delivered) log('info', 'thread status frame dropped: no live session');
      })
      .catch(error => log('warn', 'thread status frame faulted', { error: String(error) }))
      .finally(() => {
        threadStatusInFlight = false;
        if (threadStatusRefreshPending) {
          threadStatusRefreshPending = false;
          if (!shuttingDown) publishThreadStatus();
        }
      });
  }

  function requestThreadStatusRefresh(): void {
    if (shuttingDown) return;
    if (threadStatusInFlight) {
      threadStatusRefreshPending = true;
      return;
    }
    publishThreadStatus();
  }
  function publishBleProxyStatus(): void {
    if (config.bleRadio === undefined || config.bleRadio.kind === 'esphome') {
      void transportFactory.sendData(
        buildBleProxyLinkStatusPayload({ isConnected: false }, new Date().toISOString()),
        MatterDataKind.BleProxyLinkStatus,
      );
    } else if (latestBleProxyStatus) {
      void transportFactory.sendData(latestBleProxyStatus, MatterDataKind.BleProxyLinkStatus);
    }
  }

  function publishNodeReachability(): void {
    if (controller === undefined) return;

    let snapshot;
    try {
      snapshot = controller.nodeReachability(new Date().toISOString());
    } catch (error) {
      log('warn', 'could not read node reachability', { error: String(error) });
      return;
    }

    void transportFactory
      .sendData(snapshot, MatterDataKind.NodeReachability)
      .then(delivered => {
        if (!delivered) log('info', 'node reachability frame dropped: no live session');
      })
      .catch(error => log('warn', 'node reachability frame faulted', { error: String(error) }));
  }

  client.start();
  const healthTimer = setInterval(publishHealth, config.healthIntervalMs);
  healthTimer.unref();

  const nodeReachabilityTimer = setInterval(publishNodeReachability, config.nodeReachabilityIntervalMs);
  nodeReachabilityTimer.unref();

  const threadStatusTimer = setInterval(publishThreadStatus, config.thread.statusIntervalSeconds * 1000);
  threadStatusTimer.unref();

  log('info', 'adapter started', {
    instanceId: config.instanceId,
    version: config.appVersion,
    implementedKinds: owner.implementedKinds.length,
    mdnsNetworkInterface: mdnsNetworkInterface ?? '(unset — matter.js announces on every interface)',
    mdnsScope: config.mdns.kind,
    ...(config.mdns.kind === 'subnet' ? { mdnsNetworkSubnet: config.mdns.subnet } : {}),
    threadSource: threadSource.kind,
    ...adapterStartupDiagnostics(),
  });

  return {
    client,
    owner,
    get store(): ReeveKvStore | undefined {
      return store;
    },
    storageReady,
    emitData: (payload, dataKind) => transportFactory.sendData(payload, dataKind),
    async stop(): Promise<void> {
      shuttingDown = true;
      stopEpskcHelpers();
      clearInterval(healthTimer);
      clearInterval(nodeReachabilityTimer);
      clearInterval(threadStatusTimer);
      threadSource.close?.();
      clearStorageRetry();

      const bounded = async (work: Promise<unknown>, budgetMs: number, whenLate: string): Promise<void> => {
        let timer: NodeJS.Timeout | undefined;
        try {
          await Promise.race([
            work.catch(error => log('error', `${whenLate} (it faulted)`, { error: String(error) })),
            new Promise<void>(resolve => {
              timer = setTimeout(() => {
                log('warn', whenLate, { budgetMs });
                resolve();
              }, budgetMs);
              timer.unref();
            }),
          ]);
        } finally {
          if (timer !== undefined) clearTimeout(timer);
        }
      };

      if (bootstrapInFlight !== undefined) {
        await Promise.race([
          bootstrapInFlight.catch(() => undefined),
          new Promise<void>(resolve => {
            const timer = setTimeout(() => {
              log('warn', 'storage bootstrap did not settle within the shutdown budget; continuing');
              resolve();
            }, SHUTDOWN_FLUSH_BUDGET_MS);
            timer.unref();
          }),
        ]);
      }

      await bounded(subscriptions.closeAll(), 3_000, 'subscriptions did not close within the budget');
      stopIcdWatch?.();
      stopIcdWatch = undefined;
      inboundPosture?.dispose();
      inboundPosture = undefined;
      borderRouters?.close();
      borderRouters = undefined;

      if (controllerNode !== undefined) {
        try {
          await controller?.releasePeers();
          await Promise.race([
            controllerNode.close(),
            new Promise<void>(resolve => {
              const timer = setTimeout(() => {
                log('warn', 'matter controller did not close within the budget; continuing shutdown');
                resolve();
              }, SHUTDOWN_FLUSH_BUDGET_MS);
              timer.unref();
            }),
          ]);
        } catch (error) {
          log('error', 'matter controller could not be closed cleanly', { error: String(error) });
        }
        controllerNode = undefined;
        controller = undefined;
        otaProvider = undefined;
      }

      if (bleEnvironment !== undefined) {
        const { closeBleCentral } = await import('./matter/ble.js');
        const environment = bleEnvironment;
        bleEnvironment = undefined;
        await bounded(closeBleCentral(environment), 1_000, 'the BLE central did not close within the budget');
      }

      const closeStorage = async (): Promise<void> => {
        const manager = controllerStorageManager;
        controllerStorageManager = undefined;
        await eventMarkStore?.close?.();
        eventMarkStore = undefined;
        const { closeDclCertificateService } = await import('./matter/environment.js');
        await closeControllerStorage(
          async () => store?.close(),
          async () => Promise.resolve(manager?.close()).catch(error =>
            log('warn', 'matter storage manager could not be closed cleanly', { error: String(error) }),
          ),
          async () => closeDclCertificateService().catch(error =>
            log('error', 'DCL certificate service could not be closed cleanly', { error: String(error) }),
          ),
        );
      };

      try {
        await Promise.race([
          closeStorage(),
          new Promise<void>(resolve => {
            const timer = setTimeout(() => {
              log('error', 'matter storage flush timed out at shutdown; the last changes are lost');
              resolve();
            }, SHUTDOWN_FLUSH_BUDGET_MS);
            timer.unref();
          }),
        ]);
      } catch (error) {
        log('error', 'matter storage could not be flushed at shutdown', { error: String(error) });
      }

      const offline = buildHealth({
        instanceId: config.instanceId,
        version: config.appVersion,
        status: 'Offline',
        implementedKinds: owner.implementedKinds,
      });
      let announced = false;
      await bounded(
        transportFactory.sendData(offline, MatterDataKind.AdapterHealth).then(sent => {
          announced = sent;
        }),
        3_000,
        'the Offline announcement did not reach the socket within the budget',
      );
      if (!announced) {
        log('info', 'no live session at shutdown; Offline not announced');
      }

      await client.stop();
    },
  };
}

async function usableBlobRoot(configured: string, report: typeof log): Promise<string> {
  const probe = join(configured, '.writable');
  try {
    await mkdir(configured, { recursive: true });
    await writeFile(probe, '');
    await rm(probe, { force: true });
    return configured;
  } catch (error) {
    const fallback = join(tmpdir(), 'reeve-matter-ota');
    await mkdir(fallback, { recursive: true }).catch(() => undefined);
    report('warn', 'the firmware image volume is unusable; images will not survive a restart', {
      configured,
      fallback,
      error: String(error),
    });
    return fallback;
  }
}

function refuseToStart(error: unknown): number {
  if (!(error instanceof ConfigError) && !(error instanceof CaCertificateError)) throw error;
  log('error', 'refusing to start', { reason: error.message });
  return 78;
}

async function main(): Promise<number> {
  try {
    applyTrustedCaCertificates();
  } catch (error) {
    return refuseToStart(error);
  }
  let config: AdapterConfig;
  try {
    config = loadConfig();
  } catch (error) {
    return refuseToStart(error);
  }

  let stopping = false;

  let handle: RunHandle;
  const onSignal = (signal: string): void => {
    if (stopping) return;
    stopping = true;
    log('info', 'shutting down', { signal });
    handle
      .stop()
      .then(() => process.exit(0))
      .catch(error => {
        log('error', 'shutdown faulted', { error: String(error) });
        process.exit(1);
      });
  };
  process.on('SIGTERM', () => onSignal('SIGTERM'));
  process.on('SIGINT', () => onSignal('SIGINT'));

  try {
    handle = run(config, {
      onStorageFatal: error => {
        log('error', 'exiting: Matter storage can no longer be persisted', { reason: error.message });
        if (stopping) return;
        stopping = true;
        handle
          .stop()
          .catch(stopError => log('error', 'shutdown faulted', { error: String(stopError) }))
          .finally(() => process.exit(75));
      },
      onInboundPostureChanged: posture => {
        log('warn', 'restarting to change the controller inbound-session posture', posture);
        setTimeout(() => {
          if (stopping) return;
          stopping = true;
          handle
            .stop()
            .catch(stopError => log('error', 'shutdown faulted', { error: String(stopError) }))
            .finally(() => process.exit(75));
        }, INBOUND_POSTURE_RESTART_GRACE_MS);
      },
    });
  } catch (error) {
    return refuseToStart(error);
  }

  process.on('unhandledRejection', reason => {
    log('error', 'unhandled rejection', { reason: String(reason) });
  });

  process.on('uncaughtException', error => {
    if (stopping) {
      log('warn', 'uncaught exception during shutdown; continuing to exit cleanly', {
        error: String(error),
      });
      return;
    }
    log('error', 'uncaught exception', { error: String(error) });
    process.exit(70);
  });

  return new Promise<number>(() => {
  });
}

if (process.argv[1] !== undefined && import.meta.url === `file://${process.argv[1]}`) {
  try {
    process.exit(await main());
  } catch (error) {
    log('error', 'fatal', { error: String(error) });
    process.exit(1);
  }
}
