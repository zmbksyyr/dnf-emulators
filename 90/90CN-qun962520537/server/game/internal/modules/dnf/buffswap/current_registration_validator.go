package buffswap

import (
	"context"
	"fmt"
)

// ErrPartMismatch allows a native client that already displayed its edit to
// restore the previous registration without changing rejected packet handling.
var ErrPartMismatch = fmt.Errorf("%w: equipment part mismatch", ErrInvalid)

type partValidatorKey struct{}

// PartValidator receives the resolved template from the owner's snapshot.
// Indexes supplied by a client never determine equipment type.
type PartValidator func(slot, list byte, itemID int64) bool

// WithPartValidator shares one request's PVF rules with both registration and
// projection, including all skill groups. The legacy wire keeps its own rules.
func WithPartValidator(ctx context.Context, check PartValidator) context.Context {
	if ctx == nil {
		ctx = context.Background()
	}
	if check == nil {
		return ctx
	}
	return context.WithValue(ctx, partValidatorKey{}, check)
}

func validPart(ctx context.Context, slot, list byte, itemID int64) bool {
	if ctx == nil {
		return true
	}
	check, _ := ctx.Value(partValidatorKey{}).(PartValidator)
	return check == nil || check(slot, list, itemID)
}
