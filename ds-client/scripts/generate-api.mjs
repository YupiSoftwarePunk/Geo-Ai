import { readFileSync, writeFileSync } from 'node:fs';

const schema = JSON.parse(readFileSync(new URL('../contracts/openapi.v1.json', import.meta.url), 'utf8'));
// Supports the JSON Schema constructs used by implemented BE-02 DTOs. New
// constructs fail generation rather than silently producing incorrect types.
function typeOf(s) {
  if (s.$ref) {
    const name = s.$ref.replace('#/components/schemas/', '');
    if (!schema.components.schemas[name]) throw new Error(`Unknown schema: ${s.$ref}`);
    return name;
  }
  if (s.anyOf) return s.anyOf.map(typeOf).join(' | ');
  if (s.oneOf) return s.oneOf.map(typeOf).join(' | ');
  if (s.allOf) return s.allOf.map(typeOf).join(' & ');
  if (s.enum) return s.enum.map(JSON.stringify).join(' | ');
  if (Array.isArray(s.type)) return s.type.map(type => typeOf({ ...s, type })).join(' | ');
  switch (s.type) {
    case 'null': return 'null';
    case 'integer': case 'number': return 'number';
    case 'string': case 'boolean': return s.type;
    case 'array': return `Array<${typeOf(s.items)}>`;
    case 'object': {
      if (!s.properties && s.additionalProperties && typeof s.additionalProperties === 'object') {
        return `Record<string, ${typeOf(s.additionalProperties)}>`;
      }
      if (s.additionalProperties) throw new Error('Unsupported mixed/dynamic object schema');
      return `{\n${Object.entries(s.properties ?? {}).map(([key, value]) =>
        `  ${JSON.stringify(key)}${s.required?.includes(key) ? '' : '?'}: ${typeOf(value)};`).join('\n')}\n}`;
    }
    default: throw new Error(`Unsupported schema: ${JSON.stringify(s)}`);
  }
}
const output = '// Generated from contracts/openapi.v1.json by npm run api:generate. Do not edit.\n\n'
  + Object.entries(schema.components.schemas).map(([name, value]) => `export type ${name} = ${typeOf(value)};`).join('\n\n') + '\n';
const target = new URL('../src/api/generated.ts', import.meta.url);
if (process.argv.includes('--check')) {
  if (readFileSync(target, 'utf8').replaceAll('\r\n', '\n') !== output) throw new Error('API types are stale. Run npm run api:generate.');
} else writeFileSync(target, output);
