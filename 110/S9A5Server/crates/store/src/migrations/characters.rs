pub(super) const MIGRATION: &str = "
CREATE TABLE IF NOT EXISTS character_id_sequence(
    account_id INTEGER PRIMARY KEY REFERENCES accounts(id),
    last_id INTEGER NOT NULL CHECK(last_id BETWEEN 0 AND 65535)
);
INSERT INTO character_id_sequence
SELECT a.id,coalesce(max(c.id),0) FROM accounts a LEFT JOIN characters c ON c.account=a.id GROUP BY a.id
ON CONFLICT(account_id) DO UPDATE SET last_id=max(last_id,excluded.last_id);
PRAGMA user_version=33;
";
