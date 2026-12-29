package com.dylan.pvf.script;

import java.util.ArrayList;
import java.util.Collection;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.regex.Pattern;

/**
 * 宠物台词表：{@code creature/script/creature.lst} 列出的全部 .wrd 里引用的句子（已按字符串表展开）。
 *
 * <p>A4 客户端自己挑台词（creature_words，DNF.exe 007E3070），再用主聊天的发送函数（007E1270）
 * 发 CMD 132，包格式和玩家打字完全一样。服务端靠这张表认出宠物台词，改发 NOTI 131，
 * 客户端（0x4220A2）就按宠物名显示。台词里的 {@code %s}、{@code %d} 等占位符按通配匹配。
 */
public final class CreatureWords {

    public static final String LIST_PATH = "creature/script/creature.lst";

    private static final Pattern PLACEHOLDER = Pattern.compile("%%|%[-+ #0]*\\d*(?:\\.\\d+)?[a-zA-Z]");

    private final Set<String> exact;
    private final List<Pattern> templates;

    private CreatureWords(Set<String> exact, List<Pattern> templates) {
        this.exact = Set.copyOf(exact);
        this.templates = List.copyOf(templates);
    }

    public static CreatureWords empty() {
        return new CreatureWords(Set.of(), List.of());
    }

    public static CreatureWords of(Collection<String> lines) {
        Set<String> exact = new HashSet<>();
        Set<String> seen = new HashSet<>();
        List<Pattern> templates = new ArrayList<>();
        for (String raw : lines) {
            if (raw == null) {
                continue;
            }
            String line = raw.trim();
            if (line.isEmpty()) {
                continue;
            }
            if (!PLACEHOLDER.matcher(line).find()) {
                exact.add(line);
                continue;
            }
            if (seen.add(line)) {
                templates.add(Pattern.compile(toRegex(line), Pattern.DOTALL));
            }
        }
        return new CreatureWords(exact, templates);
    }

    static String toRegex(String template) {
        StringBuilder sb = new StringBuilder();
        var m = PLACEHOLDER.matcher(template);
        int last = 0;
        while (m.find()) {
            sb.append(Pattern.quote(template.substring(last, m.start())));
            sb.append(m.group().equals("%%") ? "%" : ".+?");
            last = m.end();
        }
        sb.append(Pattern.quote(template.substring(last)));
        return sb.toString();
    }

    public boolean isEmpty() {
        return exact.isEmpty() && templates.isEmpty();
    }

    public int size() {
        return exact.size() + templates.size();
    }

    public boolean matches(String text) {
        if (text == null) {
            return false;
        }
        String t = text.trim();
        if (t.isEmpty()) {
            return false;
        }
        if (exact.contains(t)) {
            return true;
        }
        for (Pattern p : templates) {
            if (p.matcher(t).matches()) {
                return true;
            }
        }
        return false;
    }
}
