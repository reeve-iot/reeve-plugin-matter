import type { AdapterCommand, AdapterCommandResponse } from '@reeve-iot/workload-client';

import type { BleChannelWitness } from '../../matter/bleChannelWitness.js';
import type { MatterController, NetworkCredentials } from '../../matter/MatterController.js';
import {
  commissioningFailureKind,
  isCommissioningStepFailure,
  isThreadDatasetUnavailable,
  redactCommissioningSecrets,
} from '../../matter/errors.js';
import { isBleOnly, setupPasscode } from '../../matter/setupPayload.js';
import {
  UINT16_MAX,
  UINT32_MAX,
  optionalString,
  parsePayload,
  readBigInt,
  readOptionalUint,
  readString,
  readUint,
} from '../../protocol/matterPayloadJson.js';
import { encodeResponsePayload } from '../../protocol/matterResponseJson.js';
import type { ThreadDatasetAnswer } from '../../thread/threadSource.js';
import type { MatterCommandHandler } from '../MatterSessionOwner.js';
import { HandlerErrorCode, invalidPayload, peerFailureCode, safeMessage, typedFailure } from './common.js';
import type { BleRadioKind } from '../../matter/ble.js';

const DEFAULT_DISCOVER_TIMEOUT_SECONDS = 30;
const DEFAULT_COMMISSION_TIMEOUT_SECONDS = 120;
const MAX_TIMEOUT_SECONDS = 900;

const DISCOVER_FAILED = 'discover_failed';
const COMMISSION_FAILED = 'commission_failed';
const COMMISSION_CANCELED = 'canceled';
const THREAD_DATASET_UNAVAILABLE = 'thread_dataset_unavailable';
const BLE_RADIO_NOT_POWERED = 'ble_radio_not_powered';
const DECOMMISSION_FAILED = 'decommission_failed';
const FORGET_FAILED = 'forget_failed';

const REMOVE_PENDING = 'remove_pending';

export const CommissionControlCode = {
  Canceled: COMMISSION_CANCELED,
  ThreadDatasetUnavailable: THREAD_DATASET_UNAVAILABLE,
  BleRadioNotPowered: BLE_RADIO_NOT_POWERED,
  RemovePending: REMOVE_PENDING,
} as const;

const IMPORT_ACTION = "Use a hub's Thread network (sharing code from the hub)";

const HUB_OWN_APP = "commission the device in your hub's own app and share it to Reeve.";

const IMPORT_REMEDY = `Import your hub's Thread network first: on the Matter instance's actions choose "${IMPORT_ACTION}", then start the commissioning again.`;

const MANUAL_REMEDIES =
  `Or choose a threadSource on the Matter adapter and fill in threadBorderRouterUrl or threadDataset, or ${HUB_OWN_APP}`;

const CONFIGURED_REMEDIES =
  `Fix that Thread source, or set threadSource to None / External hub and import your hub's network ("${IMPORT_ACTION}"), or ${HUB_OWN_APP}`;

function threadDatasetMissingMessage(answer: ThreadDatasetAnswer): string {
  const base = 'This is a Thread device and the adapter has no Thread dataset to give it.';
  return answer.kind === 'unavailable'
    ? `${base} The Thread source reports: ${answer.reason}. ${CONFIGURED_REMEDIES}`
    : `${base} ${IMPORT_REMEDY} ${MANUAL_REMEDIES}`;
}

type Get = () => MatterController | undefined;

function wasStopped(signal: AbortSignal | undefined): boolean {
  return signal?.aborted === true;
}

function stopCaused(signal: AbortSignal | undefined, error: unknown): boolean {
  return wasStopped(signal) && !isCommissioningStepFailure(error);
}

function canceled(correlationId: string, startedAt: number): AdapterCommandResponse {
  return typedFailure(correlationId, {}, COMMISSION_CANCELED, 'commissioning was canceled', startedAt);
}

export function createDiscoverHandler(getController: Get): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let timeoutSeconds: number;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      timeoutSeconds = readOptionalUint(
        payload,
        'timeoutSeconds',
        MAX_TIMEOUT_SECONDS,
        DEFAULT_DISCOVER_TIMEOUT_SECONDS,
      );
    } catch (error) {
      return invalidPayload(command, error, 'discover', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return typedFailure(
        correlationId,
        { devices: [] },
        HandlerErrorCode.NotReady,
        'the Matter controller is not ready yet',
        startedAt,
      );
    }

    try {
      const devices = await controller.discover(timeoutSeconds);
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          devices: devices.map(device => ({ ...device })),
          durationMs: performance.now() - startedAt,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return typedFailure(
        correlationId,
        { devices: [] },
        DISCOVER_FAILED,
        safeMessage(error, 'discovery failed'),
        startedAt,
      );
    }
  };
}

export interface CommissionHandlerOptions {
  readonly readThreadDataset?: () => Promise<ThreadDatasetAnswer>;
  readonly bleChannelWitness?: () => BleChannelWitness | undefined;
  readonly bleRadioKind?: () => BleRadioKind | undefined;
  readonly bleOnlyFault?: () => Promise<string | undefined>;
  readonly log?: (level: 'info' | 'warn' | 'error', message: string, fields?: Record<string, unknown>) => void;
  readonly persist?: PersistStore;
}

export type PersistStore = () => Promise<void>;

const NO_BLE_SESSION_NOTE =
  'The adapter opened no BLE session to any device during this attempt. That is not evidence the device '
  + 'is absent, and on its own it does not say which of three things happened: the device is not in '
  + 'pairing mode; a radio left holding a connection from an interrupted earlier attempt keeps scanning '
  + 'and discovering normally while being unable to connect; or the radio was accepted at startup and its '
  + 'scan produced nothing at all. All three look exactly like this from here.';

const SCAN_DIAGNOSTIC =
  'To tell the third apart from the other two, set MATTER_LOG_LEVEL=debug and run one more attempt: '
  + 'the advertisement traffic is logged below info and is invisible at the default level.';

const WEDGE_RECOVERY: Record<BleRadioKind, string> = {
  proxy:
    'If the device is in pairing mode, reset the radio on its host and restart the adapter — both '
    + 'halves are needed.',
  esphome:
    'If the device is in pairing mode, power-cycle the ESPHome board and restart the adapter — this '
    + 'radio has no host-side reset.',
};

function noBleSessionNote(kind: BleRadioKind | undefined): string {
  const recovery = kind === undefined ? undefined : WEDGE_RECOVERY[kind];
  return [NO_BLE_SESSION_NOTE, recovery, SCAN_DIAGNOSTIC].filter(part => part !== undefined).join(' ');
}

interface CommissionRequest {
  readonly correlationId: string;
  readonly setupPayload: string;
  readonly timeoutSeconds: number;
  readonly wifiSsid: string | undefined;
  readonly wifiPassphrase: string | undefined;
}

function parseCommissionRequest(payloadJson: string | undefined): CommissionRequest {
  const payload = parsePayload(payloadJson);
  const correlationId = readString(payload, 'correlationId');
  const setupPayload = readString(payload, 'setupPayload');
  const timeoutSeconds = readOptionalUint(
    payload,
    'timeoutSeconds',
    MAX_TIMEOUT_SECONDS,
    DEFAULT_COMMISSION_TIMEOUT_SECONDS,
  );
  const wifiSsid = optionalString(payload, 'wifiSsid');
  const wifiPassphrase = optionalString(payload, 'wifiPassphrase');
  return { correlationId, setupPayload, timeoutSeconds, wifiSsid, wifiPassphrase };
}

async function bleOnlyFaultOf(
  bleOnlyFault: (() => Promise<string | undefined>) | undefined,
  setupPayload: string,
): Promise<string | undefined> {
  if (bleOnlyFault === undefined || !(await isBleOnly(setupPayload))) return undefined;
  return bleOnlyFault();
}

async function threadAnswerOf(
  readThreadDataset: () => Promise<ThreadDatasetAnswer>,
): Promise<ThreadDatasetAnswer> {
  try {
    return await readThreadDataset();
  } catch (error) {
    return { kind: 'unavailable', reason: safeMessage(error, 'the Thread source failed') };
  }
}

function credentialsOf(request: CommissionRequest, threadOperationalDataset: string | undefined): NetworkCredentials {
  const { wifiSsid, wifiPassphrase } = request;
  return {
    ...(wifiSsid === undefined || wifiPassphrase === undefined
      ? {}
      : { wifi: { ssid: wifiSsid, passphrase: wifiPassphrase } }),
    ...(threadOperationalDataset === undefined ? {} : { threadOperationalDataset }),
  };
}

interface CommissionFailureContext {
  readonly command: AdapterCommand;
  readonly request: CommissionRequest;
  readonly signal: AbortSignal | undefined;
  readonly startedAt: number;
  readonly answer: ThreadDatasetAnswer;
  readonly threadOperationalDataset: string | undefined;
  readonly bleAttempt: ReturnType<BleChannelWitness['beginAttempt']> | undefined;
  readonly options: CommissionHandlerOptions;
}

async function commissionFailureResponse(
  error: unknown,
  context: CommissionFailureContext,
): Promise<AdapterCommandResponse> {
  const { command, request, signal, startedAt, answer, threadOperationalDataset, bleAttempt, options } = context;
  const { correlationId, setupPayload, wifiPassphrase } = request;
  if (isThreadDatasetUnavailable(error)) {
    return typedFailure(correlationId, {}, THREAD_DATASET_UNAVAILABLE, threadDatasetMissingMessage(answer), startedAt);
  }
  if (stopCaused(signal, error)) return canceled(correlationId, startedAt);
  const noBleSession = bleAttempt !== undefined && !bleAttempt.sawChannelActivity();
  const sessionNote = noBleSession ? noBleSessionNote(options.bleRadioKind?.()) : undefined;
  const passcode = await setupPasscode(setupPayload);
  if (sessionNote !== undefined) options.log?.('warn', sessionNote, { commandKind: command.commandKind });
  return typedFailure(
    correlationId,
    {},
    commissioningFailureKind(error) ?? COMMISSION_FAILED,
    redactCommissioningSecrets(
      safeMessage(error, 'commissioning failed') + (sessionNote === undefined ? '' : ` — ${sessionNote}`),
      setupPayload,
      ...(passcode === undefined ? [] : [passcode]),
      ...(wifiPassphrase === undefined ? [] : [wifiPassphrase]),
      ...(threadOperationalDataset === undefined ? [] : [threadOperationalDataset]),
    ),
    startedAt,
  );
}

export function createCommissionHandler(
  getController: Get,
  options: CommissionHandlerOptions = {},
): MatterCommandHandler {
  const readThreadDataset = options.readThreadDataset ?? (async () => ({ kind: 'not-configured' as const }));
  const { bleChannelWitness, bleOnlyFault, persist } = options;

  return async (command: AdapterCommand, signal?: AbortSignal): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let request: CommissionRequest;
    try {
      request = parseCommissionRequest(command.payloadJson);
    } catch (error) {
      return invalidPayload(command, error, 'commission', startedAt);
    }
    const { correlationId, setupPayload, timeoutSeconds } = request;

    const controller = getController();
    if (controller === undefined) {
      return typedFailure(correlationId, {}, HandlerErrorCode.NotReady, 'the Matter controller is not ready yet', startedAt);
    }

    if (wasStopped(signal)) return canceled(correlationId, startedAt);

    const fault = await bleOnlyFaultOf(bleOnlyFault, setupPayload);
    if (fault !== undefined) {
      return typedFailure(correlationId, {}, BLE_RADIO_NOT_POWERED, fault, startedAt);
    }

    const answer = await threadAnswerOf(readThreadDataset);
    const threadOperationalDataset = answer.kind === 'dataset' ? answer.operationalDatasetTlv : undefined;

    const credentials = credentialsOf(request, threadOperationalDataset);

    const bleAttempt = bleChannelWitness?.()?.beginAttempt();
    let device: CommissionedDevice;
    try {
      device = await controller.commission(
        setupPayload,
        timeoutSeconds,
        credentials,
        {
          ...(threadOperationalDataset === undefined ? { threadDatasetMissingMessage: threadDatasetMissingMessage(answer) } : {}),
        },
        signal,
      );
    } catch (error) {
      return commissionFailureResponse(error, {
        command,
        request,
        signal,
        startedAt,
        answer,
        threadOperationalDataset,
        bleAttempt,
        options,
      });
    }
    return persistedAnswer(correlationId, device, startedAt, persist);
  };
}

export function createCommissionByAddressHandler(getController: Get, persist?: PersistStore): MatterCommandHandler {
  return async (command: AdapterCommand, signal?: AbortSignal): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let ipAddress: string;
    let port: number;
    let passcode: number;
    let discriminator: number | undefined;
    let timeoutSeconds: number;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      ipAddress = readString(payload, 'ipAddress');
      port = readUint(payload, 'port', UINT16_MAX);
      if (port === 0) {
        return typedFailure(correlationId, {}, HandlerErrorCode.InvalidPayload, '"port" must be 1..65535', startedAt);
      }
      passcode = readUint(payload, 'passcode', UINT32_MAX);
      const rawDiscriminator = payload['discriminator'];
      discriminator =
        rawDiscriminator === undefined || rawDiscriminator === null
          ? undefined
          : readUint(payload, 'discriminator', UINT16_MAX);
      timeoutSeconds = readOptionalUint(
        payload,
        'timeoutSeconds',
        MAX_TIMEOUT_SECONDS,
        DEFAULT_COMMISSION_TIMEOUT_SECONDS,
      );
    } catch (error) {
      return invalidPayload(command, error, 'commission.by-address', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return typedFailure(correlationId, {}, HandlerErrorCode.NotReady, 'the Matter controller is not ready yet', startedAt);
    }

    if (wasStopped(signal)) return canceled(correlationId, startedAt);

    let device: CommissionedDevice;
    try {
      device = await controller.commissionByAddress(
        ipAddress,
        port,
        passcode,
        discriminator,
        timeoutSeconds,
        signal,
      );
    } catch (error) {
      if (stopCaused(signal, error)) return canceled(correlationId, startedAt);
      return typedFailure(
        correlationId,
        {},
        commissioningFailureKind(error) ?? COMMISSION_FAILED,
        redactCommissioningSecrets(safeMessage(error, 'commissioning failed'), String(passcode)),
        startedAt,
      );
    }
    return persistedAnswer(correlationId, device, startedAt, persist);
  };
}

export function createDecommissionHandler(getController: Get): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
    } catch (error) {
      return invalidPayload(command, error, 'decommission', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return typedFailure(
        correlationId,
        { nodeId },
        HandlerErrorCode.NotReady,
        'the Matter controller is not ready yet',
        startedAt,
      );
    }

    try {
      const outcome = await controller.decommission(nodeId);

      if (!outcome.confirmed) {
        const removePendingMessage =
          'the device did not acknowledge the fabric removal and was removed locally; it still holds ' +
          'this fabric and needs a factory reset before it can be paired again';
        return {
          correlationId,
          success: false,
          errorCode: REMOVE_PENDING,
          errorMessage: removePendingMessage,
          payloadJson: encodeResponsePayload({
            correlationId,
            success: false,
            nodeId,
            errorCode: REMOVE_PENDING,
            errorMessage: removePendingMessage,
            confirmed: false,
            initiated: false,
            durationMs: performance.now() - startedAt,
          }),
          durationMs: performance.now() - startedAt,
        };
      }

      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          nodeId,
          confirmed: true,
          initiated: true,
          durationMs: performance.now() - startedAt,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return typedFailure(
        correlationId,
        { nodeId },
        peerFailureCode(error, DECOMMISSION_FAILED),
        safeMessage(error, 'decommissioning failed'),
        startedAt,
      );
    }
  };
}

export function createForgetNodeHandler(getController: Get): MatterCommandHandler {
  return async (command: AdapterCommand): Promise<AdapterCommandResponse> => {
    const startedAt = performance.now();

    let correlationId: string;
    let nodeId: bigint;
    try {
      const payload = parsePayload(command.payloadJson);
      correlationId = readString(payload, 'correlationId');
      nodeId = readBigInt(payload, 'nodeId');
    } catch (error) {
      return invalidPayload(command, error, 'node.forget', startedAt);
    }

    const controller = getController();
    if (controller === undefined) {
      return typedFailure(
        correlationId,
        { nodeId },
        HandlerErrorCode.NotReady,
        'the Matter controller is not ready yet',
        startedAt,
      );
    }

    try {
      await controller.forget(nodeId);
      return {
        correlationId,
        success: true,
        payloadJson: encodeResponsePayload({
          correlationId,
          success: true,
          nodeId,
          durationMs: performance.now() - startedAt,
        }),
        durationMs: performance.now() - startedAt,
      };
    } catch (error) {
      return typedFailure(
        correlationId,
        { nodeId },
        peerFailureCode(error, FORGET_FAILED),
        safeMessage(error, 'forgetting the node failed'),
        startedAt,
      );
    }
  };
}

type CommissionedDevice = { nodeId: bigint; vendorId: number; productId: number; deviceTypeId: number };

async function persistedAnswer(
  correlationId: string,
  device: CommissionedDevice,
  startedAt: number,
  persist: PersistStore | undefined,
): Promise<AdapterCommandResponse> {
  try {
    await persist?.();
  } catch (error) {
    return typedFailure(
      correlationId,
      { nodeId: device.nodeId },
      COMMISSION_FAILED,
      `the device was paired as node ${device.nodeId} but the adapter could not save it, so it is lost when the adapter restarts; `
        + `factory-reset the device and pair it again (${safeMessage(error, 'the store save failed')})`,
      startedAt,
    );
  }
  return commissioned(correlationId, device, startedAt);
}

function commissioned(
  correlationId: string,
  device: CommissionedDevice,
  startedAt: number,
): AdapterCommandResponse {
  return {
    correlationId,
    success: true,
    payloadJson: encodeResponsePayload({
      correlationId,
      success: true,
      nodeId: device.nodeId,
      vendorId: device.vendorId,
      productId: device.productId,
      deviceTypeId: device.deviceTypeId,
      durationMs: performance.now() - startedAt,
    }),
    durationMs: performance.now() - startedAt,
  };
}
