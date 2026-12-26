package gamewire

import "fmt"

// Current CN handlers1456a3140/14569e080 read one u32 after success.
func MenuAck() []byte { return []byte{1, 0, 0, 0, 0} }
func ValidateMenu(id uint16, p []byte) error {
	if id == 7 {
		if len(p) != 0 {
			return fmt.Errorf("character menu requires empty request")
		}
		return nil
	}
	if id != 3 || len(p) != 16 {
		return fmt.Errorf("invalid exit request")
	}
	if p[0] > 1 {
		return fmt.Errorf("unknown exit destination")
	}
	for _, v := range p[1:] {
		if v != 0 {
			return fmt.Errorf("unknown exit padding")
		}
	}
	return nil
}
