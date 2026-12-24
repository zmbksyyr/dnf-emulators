package gmrules

// KeepOneEnabled enforces the product's global single-active-rule policy.
// It never enables a disabled rule, so stopping all rules stays stopped.
func (s *Set) KeepOneEnabled(preferred string) {
	chosen := -1
	for i, rule := range s.Rules {
		if rule.Enabled && (chosen < 0 || rule.ID == preferred) {
			chosen = i
		}
		if rule.Enabled && rule.ID == preferred {
			break
		}
	}
	for i := range s.Rules {
		s.Rules[i].Enabled = s.Rules[i].Enabled && i == chosen
	}
}
