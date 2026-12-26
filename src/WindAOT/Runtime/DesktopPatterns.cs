namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopPatterns = """
        struct PatternMatch : Resource {
            std::unordered_map<Text, unsigned> indices;
            std::vector<Text> values;
            std::vector<bool> matched;
            uint32_t index(Ref name) {
                auto it = indices.find(wide(name));
                return it == indices.end() ? UINT32_MAX : it->second;
            }
        };
        struct CaptureData : Resource {
            Text value;
            bool success;
            CaptureData(const Text& content, bool ok) : value(content), success(ok) {}
        };
        static std::wregex pattern_compile(Ref input, uint32_t options, PatternMatch* result) {
            Text raw = wide(input), pattern;
            unsigned slot = 0;
            bool in_set = false;
            for (size_t pos = 0; pos < raw.size(); ++pos) {
                wchar_t ch = raw[pos];
                pattern += ch;
                if (ch == '\\' && pos + 1 < raw.size()) { pattern += raw[++pos]; continue; }
                if (ch == '[') in_set = true;
                if (ch == ']') in_set = false;
                if (ch == '(' && !in_set) {
                    if (raw.compare(pos, 3, L"(?<") == 0) {
                        size_t end = raw.find('>', pos + 3);
                        if (end == Text::npos) { raise(E_ArgumentException); return {}; }
                        ++slot;
                        if (result) result->indices[raw.substr(pos + 3, end - pos - 3)] = slot;
                        pos = end;
                    } else if (raw.compare(pos, 2, L"(?") != 0) ++slot;
                }
            }
            auto flags = std::regex_constants::ECMAScript;
            if (options & 1) flags |= std::regex_constants::icase;
            return std::wregex(pattern, flags);
        }
        static Ref pattern_search(uint32_t type, Ref input, Ref pattern, uint32_t flags) {
            if (!input || !pattern) { raise(E_ArgumentNullException); return nullptr; }
            Ref r = allocate(type, 0);
            if (!r) return nullptr;
            auto result = set_resource(r, new PatternMatch());
            try {
                auto expr = pattern_compile(pattern, flags, result);
                if (error) return nullptr;
                Text source = wide(input);
                std::wsmatch found;
                if (std::regex_search(source, found, expr)) {
                    for (auto& group : found) {
                        result->values.push_back(group.str());
                        result->matched.push_back(group.matched);
                    }
                }
            } catch (const std::regex_error&) { raise(E_ArgumentException); return nullptr; }
            return r;
        }
        static Ref pattern_replace(Ref input, Ref pattern, Ref replacement, uint32_t flags) {
            if (!input || !pattern || !replacement) { raise(E_ArgumentNullException); return nullptr; }
            try {
                auto expr = pattern_compile(pattern, flags, nullptr);
                return error ? nullptr : from_wide(std::regex_replace(wide(input), expr, wide(replacement)));
            } catch (const std::regex_error&) { raise(E_ArgumentException); return nullptr; }
        }
        static Ref pattern_group(Ref r, uint32_t slot, uint32_t type) {
            auto match = resource<PatternMatch>(r);
            Ref group = allocate(type, 0);
            bool found = slot < match->matched.size() && match->matched[slot];
            set_resource(group, new CaptureData(found ? match->values[slot] : Text(), found));
            return group;
        }
        static bool pattern_success(Ref r, uint32_t type) {
            return r->type == type ? !resource<PatternMatch>(r)->matched.empty() : resource<CaptureData>(r)->success;
        }
        static Ref pattern_value(Ref r, uint32_t type) {
            if (r->type != type) return from_wide(resource<CaptureData>(r)->value);
            auto match = resource<PatternMatch>(r);
            return from_wide(match->values.empty() ? Text() : match->values[0]);
        }
        """;
}
