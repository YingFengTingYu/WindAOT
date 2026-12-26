namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopCom = """
        // All interface pointers of an object share one IUnknown identity. While
        // the COM refcount is nonzero the associated GC handle keeps it alive.
        struct CallableObject;
        struct InterfacePointer {
            const uintptr_t* vtable;
            CallableObject* owner;
            GUID iid;
        };
        struct CallableObject {
            Ref object;
            uintptr_t root;
            ULONG count;
            std::vector<InterfacePointer> interfaces;
            explicit CallableObject(Ref r) : object(r), root(0), count(0) {}
            void add(const uintptr_t* slots, GUID iid) { interfaces.push_back(InterfacePointer{slots, this, iid}); }
            InterfacePointer* find(REFIID iid) {
                if (!interfaces.empty() && IsEqualGUID(iid, IID_IUnknown)) return &interfaces.front();
                for (auto& p : interfaces) if (IsEqualGUID(p.iid, iid)) return &p;
                return nullptr;
            }
        };
        WA_STATE std::unordered_map<Ref, CallableObject*> com_objects;
        static HRESULT STDMETHODCALLTYPE com_query(InterfacePointer* self, REFIID iid, void** result) {
            if (!result) return E_POINTER;
            ManagedExecution execution;
            *result = self->owner->find(iid);
            if (!*result) return E_NOINTERFACE;
            ++self->owner->count;
            return S_OK;
        }
        static ULONG STDMETHODCALLTYPE com_add(InterfacePointer* self) {
            ManagedExecution execution;
            return ++self->owner->count;
        }
        static ULONG STDMETHODCALLTYPE com_release(InterfacePointer* self) {
            ManagedExecution execution;
            auto identity = self->owner;
            ULONG refs = --identity->count;
            if (!refs) {
                com_objects.erase(identity->object);
                gc_handles.erase(identity->root);
                delete identity;
            }
            return refs;
        }
        WA_API void com_interfaces(CallableObject&);
        static uintptr_t expose_interface(Ref obj, REFIID iid) {
            if (!obj) return 0;
            CallableObject* identity;
            auto entry = com_objects.find(obj);
            if (entry == com_objects.end()) {
                identity = new CallableObject(obj);
                com_interfaces(*identity);
                if (!identity->find(iid)) { delete identity; raise(E_InvalidCastException); return 0; }
                identity->root = handle_new(obj);
                com_objects.emplace(obj, identity);
            } else identity = entry->second;
            auto ptr = identity->find(iid);
            if (!ptr) { raise(E_InvalidCastException); return 0; }
            ++identity->count;
            return reinterpret_cast<uintptr_t>(ptr);
        }
        """;
}
