#Requires -Version 7.2
# 使用架构检查自身的规则。行末标记仅用于生成预期的违规行号。
. (Join-Path $PSScriptRoot '../check-architecture.ps1')

$path = 'crates/store/src/characters/example.rs'
$source = @'
use rusqlite::{Connection as Db, Transaction as Tx, Savepoint as Sp};
type Conn = rusqlite::Connection;
type WriteTx<'a> = ::rusqlite::Transaction<'a>;
type Point<'a> = rusqlite::Savepoint<'a>;
Db::open(path)?; // reject
Db::transaction(&mut db)?; // reject
Conn::transaction_with_behavior(&mut db, mode)?; // reject
Db::unchecked_transaction(&db)?; // reject
Conn::savepoint(&mut db)?; // reject
Tx::new(&mut db, mode)?; // reject
WriteTx::<'_>::new(&mut db, mode)?; // reject
WriteTx::new_unchecked(&db, mode)?; // reject
Tx::commit(tx)?; // reject
WriteTx::rollback(tx)?; // reject
Tx::savepoint_with_name(&mut tx, "x")?; // reject
Sp::new(&mut db)?; // reject
Point::with_name(&mut db, "x")?; // reject
Sp::commit(point)?; // reject
Point::rollback(&mut point)?; // reject
db.execute_batch("BEGIN TRANSACTION batch;")?; // reject
db.execute_batch("BEGIN IMMEDIATE TRANSACTION batch")?; // reject
tx.execute_batch("COMMIT TRANSACTION batch;")?; // reject
db.execute_batch("SELECT 1; /* note */ END TRANSACTION batch;")?; // reject
db.execute_batch(r#"rollback transaction "batch name" to savepoint x;"#)?; // reject
db.execute_batch("ROLLBACK TRANSACTION batch")?; // reject
// Tx::commit(tx)?;
/* type Item = rusqlite::Transaction<'static>; */
let note = "use rusqlite::Connection as File; Tx::new(db, mode)";
let item = Item::new();
let file = File::open(path)?;
let sql = "SELECT 'COMMIT TRANSACTION batch;' /* BEGIN TRANSACTION batch */";
let sql = "SELECT 1; -- ROLLBACK TRANSACTION batch\nSELECT 2";
self.write(|tx| save(tx))?;
self.snapshot(|db| read(db))?;
'@

Test-StoreAccess
$lines = $source -split '\r?\n'
$expected = @(for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i].EndsWith('// reject')) { "$($path):$($i + 1)" }
})
$actual = @($issues | ForEach-Object { ($_ -split ' ')[0] })
$difference = Compare-Object $expected $actual
if ($difference) {
    throw "仓储检查命中行与样例不符。遗漏 <=，误报 =>。$($difference | Out-String)"
}
Write-Output "仓储检查样例通过，命中 $($expected.Count) 处违规"
