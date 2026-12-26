namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopXml = """
        template<class T> struct ComOwner {
            T* value;
            ComOwner() : value(nullptr) {}
            ~ComOwner() { if (value) value->Release(); }
            T* operator->() const { return value; }
            ComOwner(const ComOwner&) = delete;
            ComOwner& operator=(const ComOwner&) = delete;
        };
        static Text xml_string(IXmlReader* reader, int part) {
            const wchar_t* text = nullptr;
            UINT n = 0;
            HRESULT hr = part == 0 ? reader->GetLocalName(&text, &n) :
                         part == 1 ? reader->GetNamespaceUri(&text, &n) : reader->GetValue(&text, &n);
            return SUCCEEDED(hr) && text ? Text(text, n) : Text();
        }
        static Ref xml_events(Ref source, uint64_t max_chars, uint32_t dtd, bool preserve, uint32_t type, uint32_t failure) {
            ComOwner<IStream> input;
            ComOwner<IXmlReader> reader;
            input.value = SHCreateMemStream(data(source), source->length);
            if (!input.value || FAILED(CreateXmlReader(__uuidof(IXmlReader), reinterpret_cast<void**>(&reader.value), nullptr))) {
                raise(failure); return nullptr;
            }
            if (dtd != 0) { raise(E_NotSupportedException); return nullptr; }
            reader->SetProperty(XmlReaderProperty_DtdProcessing, DtdProcessing_Prohibit);
            reader->SetProperty(XmlReaderProperty_XmlResolver, 0);
            reader->SetProperty(XmlReaderProperty_MaxElementDepth, 512);
            if (FAILED(reader->SetInput(input.value))) { raise(failure); return nullptr; }
            std::vector<Text> tokens;
            auto emit = [&](const wchar_t* kind, const Text& name, const Text& ns, const Text& text) {
                tokens.emplace_back(kind);
                tokens.push_back(name); tokens.push_back(ns); tokens.push_back(text);
            };
            XmlNodeType kind;
            HRESULT hr;
            uint64_t characters = 0;
            while ((hr = reader->Read(&kind)) == S_OK) {
                if (kind == XmlNodeType_Element) {
                    bool empty = reader->IsEmptyElement() != 0;
                    Text name = xml_string(reader.value, 0), ns = xml_string(reader.value, 1);
                    characters += name.size() + 2;
                    emit(L"E", name, ns, {});
                    if (reader->MoveToFirstAttribute() == S_OK) {
                        do {
                            Text key = xml_string(reader.value, 0), uri = xml_string(reader.value, 1), val = xml_string(reader.value, 2);
                            characters += key.size() + val.size() + 4;
                            emit(L"A", key, uri, val);
                        } while (reader->MoveToNextAttribute() == S_OK);
                        reader->MoveToElement();
                    }
                    if (empty) emit(L"X", {}, {}, {});
                } else if (kind == XmlNodeType_EndElement) {
                    characters += xml_string(reader.value, 0).size() + 3;
                    emit(L"X", {}, {}, {});
                } else if (kind == XmlNodeType_Text || kind == XmlNodeType_CDATA || kind == XmlNodeType_Comment || kind == XmlNodeType_Whitespace) {
                    Text text = xml_string(reader.value, 2);
                    characters += text.size();
                    if (kind != XmlNodeType_Whitespace || preserve)
                        emit(kind == XmlNodeType_Comment ? L"C" : L"T", {}, {}, text);
                }
                if (max_chars && characters > max_chars) { raise(failure); return nullptr; }
            }
            if (FAILED(hr)) { raise(failure); return nullptr; }
            Ref result = new_array(type, tokens.size(), sizeof(Ref));
            Root roots[] = {{&result, false}};
            Frame frame(roots);
            if (result) for (size_t i = 0; i < tokens.size() && !error; ++i)
                store(data(result) + i * sizeof(Ref), from_wide(tokens[i]));
            return result;
        }
        """;
}
