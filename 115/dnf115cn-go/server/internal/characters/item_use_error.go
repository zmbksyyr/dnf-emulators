package characters

import "fmt"

// Structured business refusal; not inferred by parsing database error strings.
type MissingMaterialError struct {
	Template   uint32
	Have, Need uint64
}

func (e *MissingMaterialError) Error() string {
	return fmt.Sprintf("insufficient material %d: have %d want %d", e.Template, e.Have, e.Need)
}
