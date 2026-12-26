package catalog

import (
	"context"
	"database/sql"
)

// A compact source-backed fallback for operator-issued items absent from the
// gameplay drop catalog. Read-only; never changes drop pools or source rules.
func IndexedAdminItem(ctx context.Context, db *sql.DB, id uint32) (Item, error) {
	v := Item{ID: id}
	e := db.QueryRowContext(ctx, "SELECT kind,stackable,stack_limit,durability,source,sha FROM items WHERE id=?", id).Scan(&v.Kind, &v.Stackable, &v.StackLimit, &v.Durability, &v.Source.Path, &v.Source.SHA256)
	return v, e
}
