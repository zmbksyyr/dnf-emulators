package mainmission

import (
	"dfolan/internal/catalog/pvf"
	"fmt"
	"regexp"
	"strconv"
	"strings"
)

const BindingPath = "etc/characterbindcontents.cos"

type BindingRule struct {
	Name, Reset string
	Limit       int32
}

// This native .cos is a text entry (DataType 3), unlike the two token scripts.
// Keep content order: NOTI2623 identifies each group by ordinal, not by name.
func ParseBinding(text string) ([]BindingRule, error) {
	text = strings.TrimRight(text, "\x00\r\n\t ")
	cell := regexp.MustCompile("\\[[^\\]\\r\\n]+\\]|`[^`]*`|-?[0-9]+")
	var tokens []pvf.Token
	end := 0
	for _, index := range cell.FindAllStringIndex(text, -1) {
		if strings.TrimSpace(text[end:index[0]]) != "" {
			return nil, fmt.Errorf("unsupported binding script token")
		}
		s := text[index[0]:index[1]]
		switch s[0] {
		case '[':
			tokens = append(tokens, pvf.Token{Type: 3, Text: s})
		case '`':
			tokens = append(tokens, pvf.Token{Type: 6, Text: s[1 : len(s)-1]})
		default:
			n, err := strconv.ParseInt(s, 10, 32)
			if err != nil {
				return nil, err
			}
			tokens = append(tokens, pvf.Token{Type: 0, Value: int32(n)})
		}
		end = index[1]
	}
	if strings.TrimSpace(text[end:]) != "" {
		return nil, fmt.Errorf("trailing binding script token")
	}
	fields, err := parseFields(tokens)
	if err != nil {
		return nil, err
	}
	var rules []BindingRule
	for _, f := range fields {
		if f.Name != "content info" || len(f.Values) != 0 {
			return nil, fmt.Errorf("unknown binding section %q", f.Name)
		}
		var r BindingRule
		if r.Name, err = requiredText(f.Children, "name"); err != nil {
			return nil, err
		}
		if r.Reset, err = requiredText(f.Children, "reset"); err != nil {
			return nil, err
		}
		if r.Limit, err = requiredInt(f.Children, "limit charac"); err != nil {
			return nil, err
		}
		if r.Limit < 1 {
			return nil, fmt.Errorf("invalid character binding limit")
		}
		for _, old := range rules {
			if old.Name == r.Name {
				return nil, fmt.Errorf("duplicate binding content %q", r.Name)
			}
		}
		rules = append(rules, r)
	}
	// Native 0x1452C94C7 forwards ordinal zero to MainMission's actor.
	if len(rules) == 0 || rules[0].Name != "MainMission" || rules[0].Reset != "daily" {
		return nil, fmt.Errorf("unsupported main mission binding contract")
	}
	return rules, nil
}
