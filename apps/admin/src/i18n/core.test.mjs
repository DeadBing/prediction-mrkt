import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import ts from "typescript";
import { hasEnglishTranslation, translateAdmin } from "./core.ts";

function dictionary(name, file) {
  const source = ts.createSourceFile(file, readFileSync(new URL(file, import.meta.url), "utf8"), ts.ScriptTarget.Latest, true);
  const entries = new Map();
  function read(object) {
    for (const entry of object.properties) {
      if (ts.isSpreadAssignment(entry) && ts.isObjectLiteralExpression(entry.expression)) read(entry.expression);
      if (!ts.isPropertyAssignment(entry) || !ts.isStringLiteral(entry.initializer)) continue;
      const key = entry.name.text;
      assert.ok(!entries.has(key), `duplicate ${name} key: ${key}`);
      entries.set(key, entry.initializer.text);
    }
  }
  for (const statement of source.statements) {
    if (!ts.isVariableStatement(statement)) continue;
    for (const declaration of statement.declarationList.declarations) {
      if (declaration.name.text === name && ts.isObjectLiteralExpression(declaration.initializer)) read(declaration.initializer);
    }
  }
  assert.ok(entries.size);
  return entries;
}

const english = dictionary("english", "./core.ts");
const placeholders = text => [...text.matchAll(/\{([A-Za-z0-9_]+)\}/g)].map(match => match[1]).sort();
for (const [key, translation] of english) assert.deepEqual(placeholders(translation), placeholders(key), key);
for (const name of ["adminErrorMessages", "adminDetailMessages"]) {
  for (const message of dictionary(name, "../lib/admin-client-api.ts").values()) {
    assert.ok(hasEnglishTranslation(message), message);
  }
}
const protocolRequired = dictionary("adminErrorMessages", "../lib/admin-client-api.ts").get("football_protocol_required");
assert.equal(protocolRequired, "Для расчёта трёх рынков два разных администратора должны подтвердить счёт за 90 минут по официальному протоколу матча.");
assert.equal(translateAdmin("en", protocolRequired), "Before the three markets can settle, two different administrators must verify the 90-minute score against the official match report.");
assert.equal(translateAdmin("en", "Возвращён"), "Refunded");
assert.equal(translateAdmin("en", "Залог возвращён"), "Bond released");
console.log("admin translation tests passed");
