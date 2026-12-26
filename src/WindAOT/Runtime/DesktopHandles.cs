namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopHandles = """
        // Each single-cast object stores a receiver and a method id. Native pointers
        // occupy the trailing bytes of id 0. The multicast case owns a flat list.
        static uint32_t delegate_id(Ref r) { return load<uint32_t>(data(r) + sizeof(Ref)); }
        static uintptr_t delegate_fn(Ref r) { return load<uintptr_t>(data(r) + sizeof(Ref) + 4); }
        static Ref native_delegate(uint32_t type, uintptr_t fn) {
            if (!fn) { raise(E_ArgumentNullException); return nullptr; }
            for (auto slot : callbacks) {
                if (slot->function != fn) continue;
                if (slot->object->type != type) { raise(E_InvalidCastException); return nullptr; }
                return slot->object;
            }
            Ref r = allocate(type, sizeof(Ref) + 4 + sizeof(uintptr_t));
            if (r) store(data(r) + sizeof(Ref) + 4, fn);
            return r;
        }
        struct InvocationList : Resource {
            std::vector<Ref> items;
            void trace() override { for (auto item : items) mark(item); }
        };
        static size_t delegate_count(Ref r) {
            return !r ? 0 : delegate_id(r) == UINT32_MAX ? resource<InvocationList>(r)->items.size() : 1;
        }
        static Ref delegate_at(Ref r, size_t i) {
            return delegate_id(r) == UINT32_MAX ? resource<InvocationList>(r)->items[i] : r;
        }
        static bool same_target(Ref x, Ref y) {
            if (x == y) return true;
            if (!x || !y || x->type != y->type || delegate_id(x) != delegate_id(y)) return false;
            if (!delegate_id(x)) return delegate_fn(x) == delegate_fn(y);
            return load<Ref>(data(x)) == load<Ref>(data(y));
        }
        static bool match_delegates(Ref x, Ref y, size_t start) {
            for (size_t k = 0; k < delegate_count(y); ++k)
                if (!same_target(delegate_at(x, start+k), delegate_at(y, k))) return false;
            return true;
        }
        static Ref edit_delegates(Ref x, Ref y, bool remove) {
            if (!x) return remove ? nullptr : y;
            if (!y) return x;
            if (x->type != y->type) { raise(E_ArgumentException); return nullptr; }
            size_t m = delegate_count(x), n = delegate_count(y), start = m;
            if (remove) {
                if (n > m) return x;
                start = m - n;
                while (!match_delegates(x, y, start)) {
                    if (start == 0) return x;
                    --start;
                }
                if (m == n) return nullptr;
                if (m == n + 1) return delegate_at(x, start == 0 ? n : 0);
            }
            Ref r = allocate(x->type, sizeof(Ref)+4);
            if (!r) return nullptr;
            store<uint32_t>(data(r)+sizeof(Ref), UINT32_MAX);
            auto list = set_resource(r, new InvocationList());
            for (size_t i = 0; i < m; ++i)
                if (i < start || i >= start+n) list->items.push_back(delegate_at(x, i));
            if (!remove) for (size_t i = 0; i < n; ++i) list->items.push_back(delegate_at(y, i));
            return r;
        }
        static Ref delegate_array(Ref r, uint32_t type) {
            size_t n = delegate_count(r);
            Ref a = new_array(type, n, sizeof(Ref));
            if (a) for (size_t i = 0; i < n; ++i) store(data(a) + i*sizeof(Ref), delegate_at(r, i));
            return a;
        }
        static bool delegate_next(byte* r, size_t index, size_t item) {
            Ref list = load<Ref>(r);
            uint32_t pos = load<uint32_t>(r + index);
            if (pos >= delegate_count(list)) return false;
            store(r + item, delegate_at(list, pos));
            store(r + index, pos+1u);
            return true;
        }

        // Ephemerons participate in the same mark loop as objects. A reachable
        // table keeps its values alive only for independently reachable keys.
        struct WeakTable : Resource {
            std::unordered_map<Ref, Ref> entries;
            Ref owner;
            explicit WeakTable(Ref r) : owner(r) {}
        };
        WA_STATE std::vector<WeakTable*> weak_tables;
        WA_STATE std::vector<Ref> weak_refs;
        WA_STATE std::unordered_map<uintptr_t, Ref> gc_handles;
        WA_STATE uintptr_t handle_counter WA_INIT(0);
        static uintptr_t handle_new(Ref item) {
            do { ++handle_counter; } while (!handle_counter || gc_handles.count(handle_counter));
            gc_handles.emplace(handle_counter, item);
            return handle_counter;
        }
        static Ref handle_read(uintptr_t id) {
            auto it = gc_handles.find(id);
            if (it == gc_handles.end()) { raise(E_InvalidOperationException); return nullptr; }
            return it->second;
        }
        static void handle_free(byte* slot) {
            if (!gc_handles.erase(load<uintptr_t>(slot))) raise(E_InvalidOperationException);
            store<uintptr_t>(slot, 0);
        }
        static Ref weak_new(uint32_t type, Ref item) {
            Ref r = allocate(type, sizeof(Ref));
            if (r) { store(data(r), item); weak_refs.push_back(r); }
            return r;
        }
        static bool weak_target(Ref r, byte* p) {
            Ref value = load<Ref>(data(r));
            store(p, value);
            return value != nullptr;
        }
        static Ref weak_table(uint32_t type) {
            Ref r = allocate(type, 0);
            if (r) weak_tables.push_back(set_resource(r, new WeakTable(r)));
            return r;
        }
        static bool weak_access(Ref table, Ref key, Ref value, byte* result, int op) {
            if (!key) { raise(E_ArgumentNullException); return false; }
            auto& entries = resource<WeakTable>(table)->entries;
            if (op == 0) {
                auto it = entries.find(key);
                store<Ref>(result, it == entries.end() ? nullptr : it->second);
                return it != entries.end();
            }
            if (op == 1) return entries.erase(key) != 0;
            if (op == 2 && entries.count(key)) { raise(E_ArgumentException); return false; }
            entries[key] = value;
            return true;
        }
        static void mark_dependents() {
            for (auto t : weak_tables) if (t->owner->marked)
                for (const auto& pair : t->entries) if (pair.first->marked) mark(pair.second);
        }
        static void prune_weak() {
            weak_refs.erase(std::remove_if(weak_refs.begin(), weak_refs.end(), [](Ref r) {
                Ref obj = load<Ref>(data(r));
                if (obj && !obj->marked) store<Ref>(data(r), nullptr);
                return !r->marked;
            }), weak_refs.end());
            weak_tables.erase(std::remove_if(weak_tables.begin(), weak_tables.end(), [](WeakTable* t) {
                if (!t->owner->marked) return true;
                for (auto i = t->entries.begin(); i != t->entries.end(); )
                    if (!i->first->marked) i = t->entries.erase(i); else ++i;
                return false;
            }), weak_tables.end());
        }
        struct SafeState : Resource {
            bool owns, disposed, closed;
            uint32_t count;
            explicit SafeState(bool owned) : owns(owned), disposed(false), closed(false), count(1) {}
        };
        typedef void (*Finalizer)(Ref);
        WA_STATE std::unordered_map<Ref, Finalizer> finalizers;
        WA_STATE std::vector<std::pair<Ref, Finalizer>> finalizer_queue;
        WA_STATE bool finalizing WA_INIT(false);
        static void mark_handles() {
            for (auto& pair : gc_handles) mark(pair.second);
            for (auto& pair : finalizer_queue) mark(pair.first);
        }
        static void queue_finalizers() {
            for (auto it = finalizers.begin(); it != finalizers.end(); ) {
                if (it->first->marked) ++it;
                else {
                    mark(it->first);
                    finalizer_queue.emplace_back(it->first, it->second);
                    it = finalizers.erase(it);
                }
            }
        }
        static void run_finalizers() {
            if (finalizing || finalizer_queue.empty()) return;
            finalizing = true;
            Ref current = nullptr, saved_error = error;
            Root roots[] = {{&current, false}, {&saved_error, false}};
            Frame frame(roots);
            while (!finalizer_queue.empty()) {
                current = finalizer_queue.back().first;
                auto fn = finalizer_queue.back().second;
                finalizer_queue.pop_back();
                error = nullptr;
                fn(current);
            }
            error = saved_error;
            finalizing = false;
        }
        WA_API void safe_release_impl(Ref r);
        WA_API bool safe_invalid(Ref r);
        static void safe_release(Ref r, bool disposing) {
            auto state = resource<SafeState>(r);
            if (!state || (disposing && state->disposed)) return;
            if (!state->count) { raise(E_ObjectDisposedException); return; }
            if (disposing) state->disposed = true;
            if (--state->count) return;
            finalizers.erase(r);
            state->closed = true;
            if (state->owns && !safe_invalid(r)) safe_release_impl(r);
        }
        static void safe_close(Ref r) { safe_release(r, true); }
        static void init_safe(Ref r, uintptr_t value, bool owned) {
            store(data(r), value);
            set_resource(r, new SafeState(owned));
            if (owned) finalizers[r] = safe_close;
        }
        static void safe_add_ref(Ref r, byte* success) {
            auto state = resource<SafeState>(r);
            if (!state || state->closed) { raise(E_ObjectDisposedException); return; }
            ++state->count;
            store<byte>(success, 1);
        }
        static void safe_invalidate(Ref r) {
            auto state = resource<SafeState>(r);
            if (state) { state->owns = false; state->closed = true; }
            finalizers.erase(r);
        }
        """;
}
