// The scanner uses ECMA identity, not display aliases. This parser accepts the
// closed subset of the names written by NodeIdentities. The type system checks
// loads and constraints and selects the canonical form only after resolution.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using Internal.TypeSystem;
using Internal.TypeSystem.Ecma;

namespace ILCompiler;

public sealed partial class WindScan
{
    private sealed class RootResolver
    {
        private readonly CompilerTypeSystemContext _context;
        private readonly Dictionary<string, string[]> _inputs;
        private readonly Dictionary<EcmaModule, Dictionary<string, TypeDefinitionHandle>> _definitions = new();

        public RootResolver(CompilerTypeSystemContext context, string[] inputs)
        {
            _context = context;
            _inputs = inputs.Select(row => row.Split('\t')).ToDictionary(cols => cols[0], StringComparer.Ordinal);
        }

        public EcmaModule Module(string name, int line, string mvid = null, string hash = null)
        {
            if (!_inputs.TryGetValue(name, out var identity)
                || mvid != null && mvid != identity[1] || hash != null && hash != identity[2])
                throw new InvalidDataException($"Assembly, MVID or SHA-256 mismatch for backend root on line {line}.");
            var module = _context.GetModuleForSimpleName(Unescape(name, line));
            var md = module.MetadataReader;
            if (md.GetGuid(md.GetModuleDefinition().Mvid).ToString("D") != identity[1]
                || NodeIdentities.Escape(md.GetString(md.GetAssemblyDefinition().Name)) != name)
                throw new InvalidDataException($"Incorrect resolved module for backend root on line {line}.");
            return module;
        }

        // Generic definitions are identified by their raw TypeDef chain. Never
        // follow a forwarded type to a different assembly just because its name
        // matches, nor silently choose between ambiguous metadata spellings.
        private EcmaType Definition(string assembly, string name, int line)
        {
            var module = Module(NodeIdentities.Escape(assembly), line);
            if (!_definitions.TryGetValue(module, out var names))
            {
                var md = module.MetadataReader;
                names = new(StringComparer.Ordinal);
                foreach (var handle in md.TypeDefinitions)
                {
                    string identity = Name(handle, 0);
                    if (!names.TryAdd(identity, handle)) names[identity] = default;
                }
                _definitions.Add(module, names);

                string Name(TypeDefinitionHandle handle, int depth)
                {
                    if (depth > 64) throw new InvalidDataException($"Invalid nested type on line {line}.");
                    var def = md.GetTypeDefinition(handle);
                    var owner = def.GetDeclaringType();
                    string local = md.GetString(def.Name);
                    if (!owner.IsNil) return Name(owner, depth + 1) + "+" + local;
                    string ns = md.GetString(def.Namespace);
                    return ns.Length == 0 ? local : ns + "." + local;
                }
            }
            if (!names.TryGetValue(name, out var key) || key.IsNil
                || name is "System.__Canon" or "System.__UniversalCanon")
                throw new InvalidDataException($"Unknown, ambiguous or canonical backend type on line {line}.");
            return module.GetType(key);
        }

        private static string Unescape(string text, int line)
        {
            if (text.IndexOf('\\') < 0) return text;
            var result = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; ++i)
            {
                if (text[i] != '\\') result.Append(text[i]);
                else if (++i == text.Length) throw new InvalidDataException($"Truncated TSV escape on line {line}.");
                else result.Append(text[i] switch
                {
                    '\\' => '\\', 't' => '\t', 'n' => '\n', 'r' => '\r',
                    _ => throw new InvalidDataException($"Invalid TSV escape on line {line}.")
                });
            }
            return result.ToString();
        }

        // Grammar: [assembly]Namespace.Type+Nested[argument,...] followed
        // by zero or more [], [*] or [, ...] suffixes. A generic argument
        // always starts with its own [assembly] prefix, never !n or __Canon.
        private sealed class Parser(RootResolver resolver, string raw, int line)
        {
            private readonly string _text = Unescape(raw, line);
            private int _at;
            private bool Eat(char c)
            {
                if (_at >= _text.Length || _text[_at] != c) return false;
                _at++;
                return true;
            }

            private InvalidDataException Error() =>
                new($"Invalid or unsupported closed type on backend root line {line}, character {_at + 1}.");

            public void End()
            {
                if (_at != _text.Length) throw Error();
            }

            public Instantiation Arguments(int arity, int depth = 0)
            {
                if (arity == 0) return Instantiation.Empty;
                var args = new TypeDesc[arity];
                for (int i = 0; i < args.Length; i++)
                {
                    if (i != 0 && !Eat(',')) throw Error();
                    args[i] = ReadType(depth);
                }
                var result = new Instantiation(args);
                if (!result.CheckValidInstantiationArguments()) throw Error();
                return result;
            }

            public TypeDesc ReadType(int depth = 0)
            {
                if (depth > 64 || !Eat('[')) throw Error();
                int start = _at;
                while (_at < _text.Length && _text[_at] is not (']' or '[')) _at++;
                if (_at == start || !Eat(']')) throw Error();
                string assembly = _text[start..(_at - 1)];
                start = _at;
                while (_at < _text.Length && _text[_at] is not ('[' or ']' or ',' or '&' or '*')) _at++;
                if (start == _at) throw Error();
                var definition = resolver.Definition(assembly, _text[start.._at], line);
                if (definition.IsVoid || definition.IsModuleType) throw Error();
                TypeDesc type = definition;
                if (definition.IsGenericDefinition)
                {
                    if (!Eat('[')) throw Error();
                    var args = Arguments(definition.Instantiation.Length, depth + 1);
                    if (!Eat(']')) throw Error();
                    type = resolver._context.GetInstantiatedType(definition, args);
                    if (!type.CheckConstraints())
                        throw new InvalidDataException($"Unsatisfied generic type constraint on backend root line {line}.");
                }
                if (type.IsCanonicalSubtype(CanonicalFormKind.Any)) throw Error();
                resolver._context.EnsureLoadableType(type);
                while (Eat('['))
                {
                    if (++depth > 64) throw Error();
                    int rank = -1;
                    if (Eat('*')) rank = 1;
                    else if (Eat(','))
                    {
                        rank = 2;
                        while (Eat(',')) rank++;
                    }
                    if (rank > 32 || !Eat(']')) throw Error();
                    type = resolver._context.GetArrayType(type, rank);
                    resolver._context.EnsureLoadableType(type);
                }
                return type;
            }
        }

        public MetadataType Owner(MetadataType definition, string[] cols, int line)
        {
            if (cols.Length == 6)
            {
                if (definition.IsGenericDefinition)
                    throw new InvalidDataException($"An open backend owner requires concrete arguments on line {line}.");
                return definition;
            }
            var parser = new Parser(this, cols[6], line);
            var type = parser.ReadType();
            parser.End();
            if (type is not MetadataType owner || owner.GetTypeDefinition() != definition)
                throw new InvalidDataException($"Owner and token mismatch for backend root on line {line}.");
            return owner;
        }

        public MethodDesc Method(EcmaMethod definition, string[] cols, int line)
        {
            var owner = Owner(definition.OwningType, cols, line);
            MethodDesc method = owner is InstantiatedType type
                ? _context.GetMethodForInstantiatedType(definition, type) : definition;
            var parser = new Parser(this, cols.Length == 8 ? cols[7] : "", line);
            Instantiation args = parser.Arguments(definition.Instantiation.Length);
            parser.End();
            if (args.Length != 0)
                method = _context.GetInstantiatedMethod(method, args);
            if (method.IsGenericMethodDefinition || !method.CheckConstraints())
                throw new InvalidDataException($"Unsatisfied generic method constraint on backend root line {line}.");
            _context.EnsureLoadableMethod(method);
            return method;
        }

        public FieldDesc Field(EcmaField definition, string[] cols, int line)
        {
            var owner = Owner(definition.OwningType, cols, line);
            return owner is InstantiatedType type
                ? _context.GetFieldForInstantiatedType(definition, type) : definition;
        }
    }
}
