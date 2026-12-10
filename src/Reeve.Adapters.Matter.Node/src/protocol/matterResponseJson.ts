export type ResponseField =
  | string
  | number
  | bigint
  | boolean
  | undefined
  | null
  | ResponseObject
  | readonly ResponseObject[];

export type ResponseObject = Readonly<Record<string, string | number | bigint | boolean | undefined | null>>;

function encodeScalar(value: string | number | bigint | boolean): string {
  switch (typeof value) {
    case 'bigint':
      return value.toString();
    case 'number':
      if (!Number.isFinite(value)) {
        throw new TypeError('a response field is not a finite number');
      }
      return JSON.stringify(value);
    case 'boolean':
      return value ? 'true' : 'false';
    default:
      return JSON.stringify(value);
  }
}

function encodeObject(entry: ResponseObject): string {
  const inner: string[] = [];
  for (const name of Object.keys(entry)) {
    const value = entry[name];
    if (value === undefined || value === null) {
      continue;
    }
    inner.push(`${JSON.stringify(name)}:${encodeScalar(value)}`);
  }
  return `{${inner.join(',')}}`;
}

export function encodeResponsePayload(fields: Readonly<Record<string, ResponseField>>): string {
  const parts: string[] = [];

  for (const [name, value] of Object.entries(fields)) {
    if (value === undefined || value === null) {
      continue;
    }

    if (Array.isArray(value)) {
      const entries = value.map((entry: ResponseObject) => encodeObject(entry));
      parts.push(`${JSON.stringify(name)}:[${entries.join(',')}]`);
      continue;
    }

    if (typeof value === 'object') {
      parts.push(`${JSON.stringify(name)}:${encodeObject(value as ResponseObject)}`);
      continue;
    }

    parts.push(`${JSON.stringify(name)}:${encodeScalar(value)}`);
  }

  return `{${parts.join(',')}}`;
}
