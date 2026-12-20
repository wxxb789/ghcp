import { oracle } from './oracle-run.ts';

const run = oracle(import.meta.url);
const fixtures = 'tests/Ghcp.CodecTests/Fixtures/JsJson';
const bitBuffer = new DataView(new ArrayBuffer(8));

const numbers = new Set([
  '0', '-0', '1', '1.0', '1E2', String(0.1 + 0.2), '0.1', '5e-7', '1e-7', '1e-6',
  '0.0000010000000000000002', '0.0000009999999999999999', '1e21', '999999999999999999999',
  '999999999999999900000', '1000000000000000100000', '9007199254740991', '9007199254740992',
  '9007199254740993', '9007199254740995', '-9007199254740993', '12345678901234567',
  '123456789012345678901', '1000000000000000128', '1.5e300', '-1e300', '1.7976931348623157e308',
  '-1.7976931348623157e308', '2.2250738585072014e-308', '2.225073858507201e-308', '5e-324',
  '4e-324', '1e-323', '2.4703282292062327e-324', '2.4703282292062328e-324', '1e400', '-1e400',
  '1e-400', '-1e-400', '1.00000000000000011102230246251565404236316680908203125',
]);

// Test both sides of the notation boundaries and the rounding of decimal spelling near powers of ten.
for (const pivot of [1e-7, 1e-6, 1e-5, 1, 1e20, 1e21, 1e22, 2 ** 53, 2 ** 63, 1e100]) {
  bitBuffer.setFloat64(0, pivot);
  const bits = bitBuffer.getBigUint64(0);
  for (const step of [-2n, -1n, 0n, 1n, 2n]) {
    bitBuffer.setBigUint64(0, bits + step);
    const neighbor = bitBuffer.getFloat64(0);
    // Keep an independent spelling that still rounds to the same binary64.
    numbers.add(neighbor.toPrecision(17));
    numbers.add((-neighbor).toPrecision(17));
  }
}

const keys = [
  '{"b":1,"2":2,"1":3,"01":4}',
  '{"4294967295":1,"4294967294":2,"4294967296":3,"0":4,"01":5,"-0":6}',
  '{"10":0,"9":1,"2":2,"002":3,"1e0":4,"+1":5,"1.0":6,"１２":7}',
  '{"b":1,"a":2,"b":3,"\\u0061":4,"3":5,"1":6,"3":7}',
  '{"x":[{"10":1,"0":2},[{"3":3,"2":2}]],"1":{"10":{"b":1,"0":2}}}',
  '{"__proto__":{"poison":true},"toString":false,"constructor":null,"0":0}',
  '{"\\ud800":1,"\\udc00":2,"\\ud800\\udc00":3,"𐀀":4,"\\ud800":5,"1":6}',
  '{"\\u2028":"\\u2029","<>&":"a/\\/b","\\u0000":"\\b\\t\\n\\f\\r\\u001f"}',
  '{"k":"\\ud800 x \\udc00 y \\ud83d\\ude00","\\u0030":1,"\\u0031":2,"空":"é"}',
  '{"42949672940":0,"0000000000":1,"99999999999999999999":2,"4294967294":3,"42":4,"12":5}',
  '{"1": {"discarded": 3}, "01":[1e21, true, false, null], "1": [ -0, 1e400, {}, [] ]}',
  '{"z":{"b":[{"\\u0033":3,"a":1,"0":0,"3":2}],"b":[]},"b":{"0":null,"":""}}',
  '["\\ud800","\\udc00","\\ud800\\udc00","\\u2028\\u2029","𐀀", "\\\\\\\""]',
  '"\\u0000\\u0001\\u007f<é>\\u2028\\u2029\\udc00\\ud800"',
];

run.json(`${fixtures}/numbers.oracle.json`, [...numbers].map(input => {
  const value = JSON.parse(input);
  return { input, expected: JSON.stringify(value), numberText: String(value) };
}));
const rawCodeUnits = '"raw \ud800 and \udc00 code units"';
run.json(`${fixtures}/keys.oracle.json`, [
  ...keys.map(input => ({ input, expected: JSON.stringify(JSON.parse(input)) })),
  {
    inputCodeUnits: Array.from(rawCodeUnits, unit => unit.charCodeAt(0)),
    expected: JSON.stringify(JSON.parse(rawCodeUnits)),
  },
]);
run.finish();
