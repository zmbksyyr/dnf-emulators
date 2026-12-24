package gmrules

func dungeonNameReference(cells []cell) string {
	for i, c := range cells {
		if c.Type == 3 && c.Text == "[name]" && i+1 < len(cells) {
			if cells[i+1].Reference != "" {
				return cells[i+1].Reference
			}
			return cells[i+1].Text
		}
	}
	return ""
}
