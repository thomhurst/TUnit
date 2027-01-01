using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace TUnit.ImpactAnalysis;

/// <summary>
/// Follows what a test can run, starting at the test. An interface or virtual call leads only to types that
/// the test can create or hand to a framework. <see cref="SourceImpact"/> instead treats every such call as
/// unknown, which keeps almost every test after an application edit.
/// Code that finds types or members by name or assembly has an unknown result, and keeps the test.
/// </summary>
internal sealed class Reachability
{
    internal sealed class Member
    {
        public HashSet<string> Calls { get; set; } = [];
        // Interface and virtual members called here. Their implementations depend on the types in use.
        public HashSet<string> Dispatches { get; set; } = [];
        public HashSet<string> Creates { get; set; } = [];
        // Types named by a type argument, typeof or an attribute. A framework can create them and call any member.
        public HashSet<string> Names { get; set; } = [];
        // Types that this code depends on in any way, such as the type of an expression or of a constant it reads.
        public HashSet<string> Uses { get; set; } = [];
        public string? Unknown { get; set; }
        // Creates the Entity Framework configurations of an assembly that the call does not name, so of any assembly.
        public bool ConfiguresModel { get; set; }
        // The assemblies of other such calls, which name theirs with typeof(X).Assembly.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public HashSet<string>? ConfiguresModelFrom { get; set; }
        // Looks up members of a type it got at run time. The type belongs to some instance the test can create.
        public bool FindsMembers { get; set; }
        // Looks up fields of a type it got at run time (e.g. GetFields). Only affected when a live type's members changed.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool FindsFields { get; set; }
        // Runs members it found by reflection, such as with MethodBase.Invoke. Those can be tests too.
        public bool InvokesMembers { get; set; }
        // The attributes on the member, its parameters and its return value, which reflection can construct without running it, and
        // the types that those attributes are given.
        public HashSet<string> Attributes { get; set; } = [];
        // Code that a module initializer hands to a library for a type, such as a factory. It runs only when code asks the
        // library for that type, so it counts once something uses the type. By the type, the members that hold that code.
        public Dictionary<string, HashSet<string>> Registers { get; set; } = [];
        // A module initializer whose code is only registrations. A change to it changes what it registers, so it counts only
        // where one of those registrations can run. Unless a declaration with the same key, such as an overload, or an equally
        // named member of another project, has other code: see Ordinary.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool OnlyRegisters { get; set; }
        // Whether a declaration of the member has code other than registrations. A member that only stands for a declaration
        // elsewhere, such as in another file of a partial type, has neither.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Ordinary { get; set; }
        // Types whose initialization a registration-only initializer takes to run no code of the repository, such as a factory
        // that a static field holds. An edit of how one is created can have removed code that the initializer used to run.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public HashSet<string>? Eager { get; set; }
        // The simple names that code mentions, where a changed name can only rebind this member when it mentions it. Null for
        // the other members: SourceImpact counts them all as rebound.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public HashSet<string>? Mentions { get; set; }
        // Types of libraries that the code can ask a library for: a type argument of a member it reaches, or of the type that
        // declares it, or a typeof. A registration of only types of libraries runs for that code.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public HashSet<string>? Asks { get; set; }
        // A registration that leaves out a [CallerLineNumber], [CallerArgumentExpression] or [CallerFilePath] argument: the compiler passes a value that
        // the comparison of its text with the merge base cannot see.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Positional { get; set; }
        // Embedded resource entries read by this member: "BaseName::Key", "BaseName::*", "*::Key", or "*::*" (#8193).
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public HashSet<string>? Resources { get; set; }
        // The member that lists the types of an assembly, such as Assembly.GetTypes. An edit that keeps the list only matters where
        // code can also run or read what it finds.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ListsTypes { get; set; }
        // Hands a type, a member or an assembly to code that can create, run or read it, such as Activator.CreateInstance.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool UsesFound { get; set; }
        // Reads attributes as objects, which runs their constructors.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool ReadsAttributes { get; set; }
        // The member that makes MVC or Razor find controllers, pages and components in the assemblies of the test host.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? FindsMvcTypes { get; set; }
        // Called methods that another type declares than the one the call looks in first: a base type, an extension class or a using static
        // directive. By name, with the types whose members and bases the call looks in, or AnyType when it can look anywhere. Such a call
        // can have bound to a method that the edit took away.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, HashSet<string>>? Fallbacks { get; set; }

        internal void AddFallback(string method, IEnumerable<string> types)
        {
            Fallbacks ??= new(StringComparer.Ordinal);
            if (!Fallbacks.TryGetValue(method, out var all))
            {
                Fallbacks.Add(method, all = new(StringComparer.Ordinal));
            }

            all.UnionWith(types);
        }
    }

    internal sealed class Type
    {
        public HashSet<string> Bases { get; set; } = [];
        // In-source interfaces that this type directly implements (or inherits, for an interface).
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public HashSet<string>? Interfaces { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsInterface { get; set; }
        public HashSet<string> Members { get; set; } = [];
        // Members that code outside the repository, or the compiler, can call once an instance exists.
        public HashSet<string> Callbacks { get; set; } = [];
        // Types of properties and serializable fields. A serializer that receives this type creates them too.
        public HashSet<string> ValueTypes { get; set; } = [];
        // The names in the base list, as TypeChanges.WrittenNames writes them, and the names that they stand for behind an alias.
        public HashSet<string> Parents { get; set; } = [];
        // Types in the declaration, such as base types and constraints. A change to one of them changes this type too.
        public HashSet<string> Uses { get; set; } = [];
        public Dictionary<string, HashSet<string>> Implements { get; set; } = [];
        // Test methods. TUnit runs each one as a test of its own, so a lookup of the members of the type does not run them.
        public HashSet<string> Tests { get; set; } = [];
        // Names of interface members that the type itself does not implement: a base type or the interface does. The type can have
        // implemented one before an edit of its own method.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public HashSet<string>? Defaults { get; set; }
    }

    /// <summary>Types that changed in any way, and members that can bind differently. Everything that uses one is affected.</summary>
    internal sealed class Touched
    {
        internal HashSet<string> Types { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Members { get; } = new(StringComparer.Ordinal);
        // Types whose member list changed (e.g. added method/constant/property/field, or edited/added/removed interface member)
        // without changing the type's own header or layout. Affects reflection/serialization via Name(type), not plain callers (#8198, #8199).
        internal HashSet<string> MembersChanged { get; } = new(StringComparer.Ordinal);
        // Interfaces that gained a member. Affects implementers of the interface, not classes that only name it as a generic base argument (#8199).
        internal HashSet<string> InterfaceMembersAdded { get; } = new(StringComparer.Ordinal);
        // Changed methods whose edit dropped a non-registration statement (or reordered/dropped a duplicate).
        // A module initializer that only registers code then counts like other changed code.
        internal HashSet<string> Dropped { get; } = new(StringComparer.Ordinal);
        // Changed registration-only initializers or type dispatchers whose edit dropped registration/dispatch statements
        // for specific types. Only tests that use one of those dropped types are affected (#8190).
        internal Dictionary<string, HashSet<string>> DroppedTypes { get; } = new(StringComparer.Ordinal);
        // Whether generated code could not be compared with that of the merge base, so any initializer may have dropped one.
        internal bool MayHaveDropped { get; set; }
        // Changed methods whose edit only added statements, with the registrations (Type::Method#position) that the merge base made
        // in the same way. A changed module initializer that only registers code changes only what the others register.
        internal Dictionary<string, HashSet<string>> Kept { get; } = new(StringComparer.Ordinal);
        // Types whose constructors, static constructor or field and property initializers the edit changed.
        internal HashSet<string> Initialized { get; } = new(StringComparer.Ordinal);
        // Touched types whose code can bind its names to other types now, such as after a changed using directive.
        internal HashSet<string> Rebound { get; } = new(StringComparer.Ordinal);
        // Methods whose declaration changed or is gone, by name, with their types. The types do not count as changed (#8324).
        internal Dictionary<string, HashSet<string>> Redeclared { get; } = new(StringComparer.Ordinal);
        // Changed methods whose edit keeps the types that the compiler writes for them, so it cannot change what Assembly.GetTypes
        // returns. The value says whether there are such types, whose members can differ (#8322).
        internal Dictionary<string, bool> KeepsTypes { get; } = new(StringComparer.Ordinal);
        // Whether the edit added or removed a type or a member that the other sets do not record.
        internal bool AddsOrRemoves { get; set; }
        // Whether a type can have stopped being one that MVC finds: it is gone, or its header changed or can name another base (#8321).
        internal bool MayLoseMvcTypes { get; set; }
        // Changed, added or removed embedded .resx entries as "BaseName::Key" (#8193).
        internal HashSet<string> Resources { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Startup members run in every test host that loads the assembly: global hooks and module initializers.</summary>
    internal sealed record Part(Dictionary<string, Member> Members, Dictionary<string, Type> Types,
        HashSet<string> Startup, HashSet<string> ModelConfigurations, HashSet<string> ModelConfigurationBases, HashSet<string>? MvcTypes = null)
    {
        internal Part() : this([], [], [], [], [], []) { }

        internal Member Member(string key)
        {
            if (!Members.TryGetValue(key, out var member))
            {
                Members.Add(key, member = new());
            }

            return member;
        }

        internal Type Type(string key)
        {
            if (!Types.TryGetValue(key, out var type))
            {
                Types.Add(key, type = new());
            }

            return type;
        }
    }

    /// <summary>The ask of code that can ask a library for any of its types, such as for List&lt;T&gt; in a generic helper.</summary>
    internal const string AnyLibraryType = "*";

    /// <summary>The prefix of the member that holds the assembly attributes of an assembly, followed by its name.</summary>
    internal const string AssemblyAttributes = "assembly:";

    private readonly Part _all = new();
    private readonly Dictionary<string, HashSet<string>> _startup = new(StringComparer.OrdinalIgnoreCase);
    // The model configurations of every indexed assembly and their base types, also of those without any.
    private readonly Dictionary<string, HashSet<string>> _modelConfigurations = new(StringComparer.OrdinalIgnoreCase);
    // For each type that MVC or Razor finds in an indexed assembly, the member that stands for what they do with it.
    private readonly Dictionary<string, HashSet<string>> _mvcTypes = new(StringComparer.OrdinalIgnoreCase);
    private Graph? _graph;

    internal void Merge(string assembly, Part part)
    {
        _graph = null;
        foreach (var (key, source) in part.Members)
        {
            var added = !_all.Members.ContainsKey(key);
            var member = _all.Member(key);
            // Equally named members of two projects merge. Each one must only register.
            member.OnlyRegisters |= source.OnlyRegisters;
            member.Ordinary |= source.Ordinary;
            if (source.Eager != null)
            {
                (member.Eager ??= new(StringComparer.Ordinal)).UnionWith(source.Eager);
            }

            member.Mentions = added ? source.Mentions : member.Mentions == null || source.Mentions == null ? null : [.. member.Mentions, .. source.Mentions];
            if (source.Asks != null)
            {
                (member.Asks ??= new(StringComparer.Ordinal)).UnionWith(source.Asks);
            }

            member.Positional |= source.Positional;
            if (source.Resources != null)
            {
                (member.Resources ??= new(StringComparer.Ordinal)).UnionWith(source.Resources);
            }

            member.ListsTypes ??= source.ListsTypes;
            member.UsesFound |= source.UsesFound;
            member.ReadsAttributes |= source.ReadsAttributes;
            member.FindsMvcTypes ??= source.FindsMvcTypes;
            foreach (var (method, types) in source.Fallbacks ?? [])
            {
                member.AddFallback(method, types);
            }

            member.Calls.UnionWith(source.Calls);
            member.Dispatches.UnionWith(source.Dispatches);
            member.Creates.UnionWith(source.Creates);
            member.Names.UnionWith(source.Names);
            member.Uses.UnionWith(source.Uses);
            member.Unknown ??= source.Unknown;
            member.ConfiguresModel |= source.ConfiguresModel;
            if (source.ConfiguresModelFrom != null)
            {
                (member.ConfiguresModelFrom ??= new(StringComparer.OrdinalIgnoreCase)).UnionWith(source.ConfiguresModelFrom);
            }

            member.FindsMembers |= source.FindsMembers;
            member.FindsFields |= source.FindsFields;
            member.InvokesMembers |= source.InvokesMembers;
            member.Attributes.UnionWith(source.Attributes);
            foreach (var (type, members) in source.Registers)
            {
                if (!member.Registers.TryGetValue(type, out var all))
                {
                    member.Registers.Add(type, all = []);
                }

                all.UnionWith(members);
            }
        }

        foreach (var (key, source) in part.Types)
        {
            var type = _all.Type(key);
            type.Bases.UnionWith(source.Bases);
            if (source.Interfaces != null)
            {
                (type.Interfaces ??= new(StringComparer.Ordinal)).UnionWith(source.Interfaces);
            }

            type.IsInterface |= source.IsInterface;
            type.Members.UnionWith(source.Members);
            type.Callbacks.UnionWith(source.Callbacks);
            type.ValueTypes.UnionWith(source.ValueTypes);
            type.Uses.UnionWith(source.Uses);
            type.Parents.UnionWith(source.Parents);
            type.Tests.UnionWith(source.Tests);
            if (source.Defaults != null)
            {
                (type.Defaults ??= new(StringComparer.Ordinal)).UnionWith(source.Defaults);
            }

            foreach (var (slot, members) in source.Implements)
            {
                if (!type.Implements.TryGetValue(slot, out var all))
                {
                    type.Implements.Add(slot, all = []);
                }

                all.UnionWith(members);
            }
        }

        _all.ModelConfigurations.UnionWith(part.ModelConfigurations);
        if (!_modelConfigurations.TryGetValue(assembly, out var configurations))
        {
            _modelConfigurations.Add(assembly, configurations = new(StringComparer.Ordinal));
        }

        configurations.UnionWith(part.ModelConfigurations);
        configurations.UnionWith(part.ModelConfigurationBases);
        if (!_startup.TryGetValue(assembly, out var startup))
        {
            _startup.Add(assembly, startup = []);
        }

        startup.UnionWith(part.Startup);
        if (!_mvcTypes.TryGetValue(assembly, out var mvcTypes))
        {
            _mvcTypes.Add(assembly, mvcTypes = []);
        }

        mvcTypes.UnionWith(part.MvcTypes ?? []);
    }

    /// <summary>
    /// Whether a removed type with this base could have configured an Entity Framework model that the code builds. Entity
    /// Framework finds configurations by their interface, so no call leads to one that is gone.
    /// </summary>
    /// <param name="removed">
    /// The base. Only one that the compilation of its project resolved to a type of the repository can prove what it was: the
    /// current type can have changed since.
    /// </param>
    /// <param name="changed">The types that changed.</param>
    internal bool MayBeModelConfiguration(TypeChanges.RemovedBase removed, IReadOnlySet<string> changed)
    {
        if (!_all.Members.Values.Any(member => member.ConfiguresModel || member.ConfiguresModelFrom != null))
        {
            return false;
        }

        if (removed.Resolved is not { } name)
        {
            return true;
        }

        var found = _all.Types.Keys.Where(key => MetadataName(key) == name).ToArray();
        return found.Length == 0 || found.Any(key => changed.Contains(key) || _all.ModelConfigurations.Contains(key));
    }

    internal bool Contains(string member) => _all.Members.ContainsKey(member);

    /// <summary>
    /// Whether a link names a changed type, or a type that a changed type is part of. A type without an index can be either.
    /// Links separate nested types with a dot.
    /// </summary>
    internal bool IsTouched(string type, Touched touched) => (_graph ??= new Graph(_all, _modelConfigurations)).IsTouched(type, touched);

    /// <summary>Whether the member list of the type, or of a type it derives from, changed. True for a type outside the index.</summary>
    internal bool MembersChangedOf(string type, Touched touched) => (_graph ??= new Graph(_all, _modelConfigurations)).MembersChangedOf(type, touched);

    /// <summary>
    /// Whether the type, or a type or interface it derives from, has a changed member with this <c>::Name</c> suffix. True for a
    /// type outside the index, which can derive from anything.
    /// </summary>
    internal bool InheritsChanged(string type, string member, Touched touched)
    {
        if (!_all.Types.ContainsKey(type))
        {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(type);
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current))
            {
                continue;
            }

            if (touched.Members.Contains(current + member))
            {
                return true;
            }

            var node = _all.Types.GetValueOrDefault(current);
            foreach (var parent in node?.Bases ?? [])
            {
                pending.Push(parent);
            }

            // IDerived : IBase names the members IBase gained, as does an implementer that inherits a default implementation.
            foreach (var parent in node?.Interfaces ?? [])
            {
                pending.Push(parent);
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the test can run a changed member or use a changed type. <c>Hit</c> is that member or type. <c>Unknown</c>
    /// says why the answer is not certain. The change cannot affect the test when both are null.
    /// </summary>
    /// <param name="type">The test class, with nested types separated by a dot.</param>
    /// <param name="assemblies">The assemblies the test host loads.</param>
    /// <param name="hosts">The assemblies of the test host itself, whose own top-level statements run before every test.</param>
    internal (string? Hit, string? Unknown) Follow(string type, string method, IReadOnlyCollection<string> assemblies, IReadOnlySet<string> changed,
        Touched? touched = null, IReadOnlyCollection<string>? hosts = null) =>
        (_graph ??= new Graph(_all, _modelConfigurations)).Follow(type, method, assemblies.SelectMany(a => _startup.GetValueOrDefault(a) ?? [])
            .Concat((hosts ?? []).Select(EntryPointKey)), changed, touched ?? Nothing,
            // An assembly without an index can have any of them.
            assemblies.All(_mvcTypes.ContainsKey) ? assemblies.SelectMany(a => _mvcTypes[a]) : null);

    /// <summary>The key of a test host's own top-level statements, apart from the <c>Program::&lt;Main&gt;$</c> of other projects.</summary>
    internal static string EntryPointKey(string? assembly) => "<entry " + assembly + ">::<Main>$";

    /// <summary>Whether the compilation is a test executable, which runs its own entry point before its tests.</summary>
    internal static bool IsTestHost(Compilation compilation) =>
        compilation.ReferencedAssemblyNames.Any(name => name.Name == "Microsoft.Testing.Platform");

    private static readonly Touched Nothing = new();

    // The manifest and recordings write Type`1 where source keys write Type<T>. Type parameter lists hold only
    // names, commas and spaces, so every dot separates two names.
    internal static string MetadataName(string key) => string.Join(".", key.Split('.').Select(part =>
        part.IndexOf('<') is var start && start < 0 ? part : part[..start] + "`" + (part.Count(c => c == ',') + 1)));

    // Stands for every type where a call can look for a method anywhere, which is not the key of a type.
    private const string AnyType = "*";

    // Integer IDs and reused buffers: a large suite follows thousands of tests through tens of thousands of members.
    private sealed class Graph
    {
        private sealed record Node(string Key, int[] Calls, int[] Dispatches, int[] Creates, int[] Names, int[] Uses, string? Unknown, bool FindsMembers,
            bool FindsFields, bool InvokesMembers, int[] Attributes, (int Type, int[] Members)[] Registers, bool OnlyRegisters, string[] Eager, int[] Asks, bool Positional,
            string[] Resources, string? ListsTypes, bool UsesFound, bool ReadsAttributes, string? FindsMvcTypes, Dictionary<string, HashSet<string>>? Fallbacks);
        private sealed record TypeNode(int[] Bases, int[] Members, int[] Tests, int[] Callbacks, int[] ValueTypes, (int Slot, int[] Members)[] Implements);

        private readonly Dictionary<string, int> _members = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _types = new(StringComparer.Ordinal);
        // The manifest writes Type`1 where source keys write Type<T>.
        private readonly Dictionary<string, List<string>> _genericTypes = new(StringComparer.Ordinal);
        private readonly Part _source;
        private readonly Node?[] _nodes;
        private readonly TypeNode?[] _typeNodes;
        private readonly List<(int Type, int[] Members)>?[] _implementations;
        private readonly int[] _seen;
        private readonly int[] _dispatched;
        private readonly int[] _live;
        private readonly int[] _named;
        private readonly int[] _namedTests;
        private readonly int[] _used;
        // The types of libraries that a registration counts for, which code that asks for AnyLibraryType can ask for.
        private readonly int[] _libraryTypes;
        private readonly int _anyLibraryType;
        // The attributes of all indexed code, which code that searches an assembly can create.
        private readonly int[] _attributeTypes;
        // Registrations for types that nothing used yet in this run.
        private readonly Dictionary<int, List<int[]>> _waiting = [];
        // Dropped registrations/branches for types that nothing used yet in this run, mapped to the initializer/dispatcher key.
        private readonly Dictionary<int, string> _waitingDropped = [];
        // Registrations of a changed module initializer that only registers, with its key. Each one counts as changed.
        private readonly Dictionary<int, string> _changedRegistrations = [];
        private readonly Stack<int> _pending = new();
        private readonly List<int> _liveTypes = [];
        private bool _findsMembers;
        private bool _findsFields;
        // Whether code that the test reaches runs members that it finds, so a lookup can reach tests too.
        private bool _invokesMembers;
        // Changed members that the current sources no longer declare, by the type that declared them.
        private readonly Dictionary<int, string> _removed = [];
        private string? _typeHit;
        // Judged once for all tests.
        private Touched? _touched;
        private (int Types, int Members, int MembersChanged, int InterfaceMembersAdded, int Resources, int Redeclared) _touchedCount;
        private bool[] _touchedTypes = [];
        // The types in which a call can have found a method whose declaration changed: its type and those that inherit it, by its name.
        private readonly Dictionary<string, HashSet<string>> _redeclaredIn = new(StringComparer.Ordinal);
        private bool[] _membersChanged = [];
        private bool[] _resourceMatched = [];
        // A changed type nested in this one, possibly removed.
        private readonly Dictionary<int, string> _touchedInside = [];
        private int _run;

        internal Graph(Part source, Dictionary<string, HashSet<string>> modelConfigurations)
        {
            _source = source;
            var nodes = new List<Node?>();
            var typeNodes = new List<TypeNode?>();
            int[] Members(IEnumerable<string> keys) => keys.Select(key => Id(_members, key)).ToArray();
            int[] Types(IEnumerable<string> keys) => keys.Select(key => Id(_types, key)).ToArray();
            foreach (var (key, member) in source.Members)
            {
                var node = new Node(key, Members(member.Calls), Members(member.Dispatches), Types(member.Creates),
                    Types(member.Names.Concat(ModelConfigurations(member))),
                    Types(member.Uses), member.Unknown, member.FindsMembers, member.FindsFields, member.InvokesMembers, Types(member.Attributes),
                    member.Registers.Select(pair => (Id(_types, pair.Key), Members(pair.Value))).ToArray(), member.OnlyRegisters && !member.Ordinary,
                    member.Eager?.ToArray() ?? [], Types(member.Asks ?? []), member.Positional, member.Resources?.ToArray() ?? [],
                    member.ListsTypes, member.UsesFound, member.ReadsAttributes, member.FindsMvcTypes, member.Fallbacks);
                Set(nodes, Id(_members, key), node);
            }

            // An assembly without an index can get its configurations from anywhere. A base type of a library has no index.
            IEnumerable<string> ModelConfigurations(Member member) =>
                (member.ConfiguresModel || member.ConfiguresModelFrom?.All(modelConfigurations.ContainsKey) == false ? modelConfigurations.Values.SelectMany(types => types)
                    : member.ConfiguresModelFrom?.SelectMany(assembly => modelConfigurations[assembly]) ?? []).Where(source.Types.ContainsKey);

            foreach (var (key, type) in source.Types)
            {
                Set(typeNodes, Id(_types, key), new TypeNode(Types(type.Bases), Members(type.Members.Except(type.Tests)), Members(type.Tests), Members(type.Callbacks),
                    Types(type.ValueTypes), type.Implements.Select(pair => (Id(_members, pair.Key), Members(pair.Value))).ToArray()));
                if (key.Contains('<'))
                {
                    // Two projects can name the type parameters of equally named types differently.
                    if (!_genericTypes.TryGetValue(MetadataName(key), out var keys))
                    {
                        _genericTypes.Add(MetadataName(key), keys = []);
                    }

                    keys.Add(key);
                }
            }

            _attributeTypes = source.Members.Values.SelectMany(member => member.Attributes).Distinct(StringComparer.Ordinal).Select(key => _types[key]).ToArray();
            _anyLibraryType = Id(_types, AnyLibraryType);
            _libraryTypes = source.Members.Values.SelectMany(member => member.Registers.Keys).Where(key => !source.Types.ContainsKey(key))
                .Distinct(StringComparer.Ordinal).Select(key => _types[key]).ToArray();
            Set(nodes, _members.Count, null);
            Set(typeNodes, _types.Count, null);
            _nodes = nodes.ToArray();
            _typeNodes = typeNodes.ToArray();
            _implementations = new List<(int, int[])>?[_nodes.Length];
            for (var type = 0; type < _typeNodes.Length; type++)
            {
                foreach (var (slot, members) in _typeNodes[type]?.Implements ?? [])
                {
                    (_implementations[slot] ??= []).Add((type, members));
                }
            }

            _seen = new int[_nodes.Length];
            _dispatched = new int[_nodes.Length];
            _live = new int[_typeNodes.Length];
            _named = new int[_typeNodes.Length];
            _namedTests = new int[_typeNodes.Length];
            _used = new int[_typeNodes.Length];

            static int Id(Dictionary<string, int> ids, string key)
            {
                if (!ids.TryGetValue(key, out var id))
                {
                    ids.Add(key, id = ids.Count);
                }

                return id;
            }

            static void Set<T>(List<T?> list, int index, T? value) where T : class
            {
                while (list.Count <= index)
                {
                    list.Add(null);
                }

                list[index] = value;
            }
        }

        // A change to a type also changes the types whose declarations use it, such as derived types.
        private void Touch(Touched touched)
        {
            var counts = (touched.Types.Count, touched.Members.Count, touched.MembersChanged.Count, touched.InterfaceMembersAdded.Count, touched.Resources.Count,
                touched.Redeclared.Values.Sum(types => types.Count));
            if (_touched == touched && _touchedCount == counts)
            {
                return;
            }

            _touched = touched;
            _touchedCount = counts;
            _touchedTypes = new bool[_typeNodes.Length];
            _membersChanged = new bool[_typeNodes.Length];
            _resourceMatched = new bool[_nodes.Length];
            if (touched.Resources.Count > 0)
            {
                for (var i = 0; i < _nodes.Length; i++)
                {
                    if (_nodes[i] is { Resources.Length: > 0 } node &&
                        node.Resources.Any(read => touched.Resources.Any(changed => ResxImpact.Matches(read, changed))))
                    {
                        _resourceMatched[i] = true;
                    }
                }
            }
            _touchedInside.Clear();
            foreach (var key in touched.Types)
            {
                for (var end = key.LastIndexOf('.'); end > 0; end = key.LastIndexOf('.', end - 1))
                {
                    if (_types.TryGetValue(key[..end], out var container))
                    {
                        _touchedInside.TryAdd(container, key);
                    }
                }
            }

            var users = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var derived = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var implementers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (key, type) in _source.Types)
            {
                foreach (var used in type.Uses.Concat(type.Bases))
                {
                    if (!users.TryGetValue(used, out var list))
                    {
                        users.Add(used, list = []);
                    }

                    list.Add(key);
                }

                foreach (var baseType in type.Bases)
                {
                    if (!derived.TryGetValue(baseType, out var list))
                    {
                        derived.Add(baseType, list = []);
                    }

                    list.Add(key);
                }

                foreach (var iface in type.Interfaces ?? [])
                {
                    if (!implementers.TryGetValue(iface, out var list))
                    {
                        implementers.Add(iface, list = []);
                    }

                    list.Add(key);
                }
            }

            var pending = new Stack<string>(touched.Types);

            // An added interface member affects concrete implementers of that interface (and sub-interfaces' implementers),
            // NOT classes that only name the interface as a generic base argument like HubBase<IClient> (#8199).
            if (touched.InterfaceMembersAdded.Count > 0)
            {
                var ifacePending = new Stack<string>(touched.InterfaceMembersAdded);
                var ifaceSeen = new HashSet<string>(StringComparer.Ordinal);
                while (ifacePending.TryPop(out var iface))
                {
                    if (!ifaceSeen.Add(iface))
                    {
                        continue;
                    }

                    if (_types.TryGetValue(iface, out var ifaceId))
                    {
                        _membersChanged[ifaceId] = true;
                    }

                    foreach (var impl in implementers.GetValueOrDefault(iface) ?? [])
                    {
                        if (_source.Types.TryGetValue(impl, out var implType) && implType.IsInterface)
                        {
                            ifacePending.Push(impl);
                        }
                        else
                        {
                            pending.Push(impl);
                        }
                    }
                }
            }

            // Reflection over a derived type sees inherited members from its base types.
            if (touched.MembersChanged.Count > 0)
            {
                var memberPending = new Stack<string>(touched.MembersChanged);
                var memberSeen = new HashSet<string>(StringComparer.Ordinal);
                while (memberPending.TryPop(out var key))
                {
                    if (!memberSeen.Add(key))
                    {
                        continue;
                    }

                    if (_types.TryGetValue(key, out var id))
                    {
                        _membersChanged[id] = true;
                    }

                    foreach (var child in derived.GetValueOrDefault(key) ?? [])
                    {
                        memberPending.Push(child);
                    }

                    // An interface's member list includes the members of the interfaces it extends.
                    foreach (var child in implementers.GetValueOrDefault(key) ?? [])
                    {
                        if (_source.Types.TryGetValue(child, out var childType) && childType.IsInterface)
                        {
                            memberPending.Push(child);
                        }
                    }
                }
            }

            // An interface call can have run the method before its declaration changed, and runs a default now. No call shows that.
            _redeclaredIn.Clear();
            foreach (var (method, types) in touched.Redeclared)
            {
                var redeclared = new Stack<string>(types);
                var redeclaredSeen = new HashSet<string>(StringComparer.Ordinal);
                _redeclaredIn.Add(method, redeclaredSeen);
                while (redeclared.TryPop(out var key))
                {
                    if (!redeclaredSeen.Add(key))
                    {
                        continue;
                    }

                    if (_source.Types.GetValueOrDefault(key)?.Defaults?.Contains(method) == true)
                    {
                        pending.Push(key);
                    }

                    foreach (var child in (derived.GetValueOrDefault(key) ?? []).Concat(implementers.GetValueOrDefault(key) ?? []))
                    {
                        redeclared.Push(child);
                    }
                }
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (pending.TryPop(out var key))
            {
                if (!seen.Add(key))
                {
                    continue;
                }

                if (_types.TryGetValue(key, out var id))
                {
                    _touchedTypes[id] = true;
                }

                foreach (var user in users.GetValueOrDefault(key) ?? [])
                {
                    pending.Push(user);
                }
            }
        }

        internal bool IsTouched(string type, Touched touched)
        {
            Touch(touched);
            return !_source.Types.ContainsKey(type) || _touchedTypes[_types[type]];
        }

        internal bool MembersChangedOf(string type, Touched touched)
        {
            Touch(touched);
            return !_source.Types.ContainsKey(type) || !_types.TryGetValue(type, out var id) || _membersChanged[id];
        }

        private string TypeName(int id) => _types.First(pair => pair.Value == id).Key;

        internal (string? Hit, string? Unknown) Follow(string testType, string method, IEnumerable<string> startup, IReadOnlySet<string> changed, Touched touched,
            IEnumerable<string>? mvcTypes)
        {
            Touch(touched);
            _run++;
            _pending.Clear();
            _liveTypes.Clear();
            _findsMembers = false;
            _findsFields = false;
            _invokesMembers = false;
            _waiting.Clear();
            _waitingDropped.Clear();
            _changedRegistrations.Clear();
            _removed.Clear();
            _typeHit = null;
            foreach (var key in changed)
            {
                // Reflection can still name a removed member, and fail when it is gone.
                if ((!_members.TryGetValue(key, out var id) || _nodes[id] == null) && key.IndexOf("::", StringComparison.Ordinal) is > 0 and var separator &&
                    _types.TryGetValue(key[..separator], out var declaring))
                {
                    _removed.TryAdd(declaring, key);
                }
            }

            var testTypes = _genericTypes.GetValueOrDefault(testType) ?? [testType];
            if (!_source.Types.ContainsKey(testTypes[0]))
            {
                return (null, testType);
            }

            foreach (var key in startup)
            {
                Push(_members.GetValueOrDefault(key, -1));
            }

            // A test can be declared in a base class. The framework also runs both constructors.
            var declared = false;
            var chain = new Stack<string>(testTypes);
            // Projects can declare equally named types, and their merged base types can form a cycle.
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (chain.TryPop(out var current))
            {
                if (!visited.Add(current))
                {
                    continue;
                }

                foreach (var name in (string[])[method, ".ctor", ".cctor", ".initializers"])
                {
                    if (_members.TryGetValue(current + "::" + name, out var id))
                    {
                        declared |= name == method && _nodes[id] != null;
                        Push(id);
                    }
                }

                foreach (var parent in _source.Types.GetValueOrDefault(current)?.Bases ?? [])
                {
                    chain.Push(parent);
                }
            }

            if (!declared)
            {
                return (null, testType + "::" + method);
            }

            foreach (var type in testTypes)
            {
                Live(_types[type]);
            }

            string? unknown = null;
            string? listsTypes = null;
            var usesFound = false;
            var readsAttributes = false;
            var foundAttributes = false;
            var foundMvcTypes = false;
            while (_typeHit == null && _pending.TryPop(out var current))
            {
                if (_nodes[current] is not { } node)
                {
                    continue;
                }

                if (_changedRegistrations.Count > 0 && _changedRegistrations.TryGetValue(current, out var initializer))
                {
                    return (initializer, null);
                }

                // Creating such a factory may have run code before the edit, as the initializer runs: that code ran for every test.
                if (node.Eager.Length > 0 && node.Eager.Any(touched.Initialized.Contains))
                {
                    return (node.Key, null);
                }

                // The call can have run a method whose declaration the edit changed, and binds to another type now.
                if (_redeclaredIn.Count > 0 && node.Fallbacks?.Any(pair => _redeclaredIn.TryGetValue(pair.Key, out var types) &&
                        (pair.Value.Contains(AnyType) || pair.Value.Overlaps(types))) == true)
                {
                    return (node.Key, null);
                }

                // A changed module initializer that only registers code changes nothing until a registration runs.
                var changes = changed.Contains(node.Key) || touched.Members.Contains(node.Key) || _resourceMatched[current];
                if (changes && (!node.OnlyRegisters || touched.MayHaveDropped || touched.Dropped.Contains(node.Key)))
                {
                    return (node.Key, null);
                }

                // Dropped registration statements or dispatch branches only affect tests that use the dropped type(s) (#8190).
                if (changes && node.OnlyRegisters && touched.DroppedTypes.TryGetValue(node.Key, out var droppedTypes))
                {
                    foreach (var droppedType in droppedTypes)
                    {
                        foreach (var typeId in ResolveDroppedTypes(droppedType))
                        {
                            if (_used[typeId] == _run)
                            {
                                return (node.Key, null);
                            }

                            _waitingDropped.TryAdd(typeId, node.Key);
                        }
                    }
                }

                // Of an edit that only added registrations, those that the merge base made too did not change.
                var kept = changes ? touched.Kept.GetValueOrDefault(node.Key) : null;
                foreach (var type in node.Uses)
                {
                    if (_touchedTypes[type])
                    {
                        // A registration whose type argument binds to another type no longer registers the old one.
                        if (!node.OnlyRegisters || touched.Rebound.Contains(TypeName(type)))
                        {
                            return (TypeName(type), null);
                        }

                        changes = true;
                        // The type that declares the initializer is touched by the edit of the initializer itself, such as in generated
                        // output, which counts every type it declares as changed. What it registers depends on its statements only.
                        if (kept != null && !node.Key.StartsWith(TypeName(type) + "::", StringComparison.Ordinal))
                        {
                            kept = null;
                        }
                    }

                    Use(type);
                }

                foreach (var (type, members) in node.Registers)
                {
                    if (changes)
                    {
                        foreach (var member in members)
                        {
                            if (kept == null || _nodes[member] is not { Positional: false } registration || !kept.Contains(registration.Key))
                            {
                                _changedRegistrations.TryAdd(member, node.Key);
                            }
                        }
                    }

                    if (_used[type] == _run)
                    {
                        PushAll(members);
                    }
                    else if (_waiting.TryGetValue(type, out var waiting))
                    {
                        waiting.Add(members);
                    }
                    else
                    {
                        _waiting.Add(type, [members]);
                    }
                }

                if (node.Unknown != null)
                {
                    unknown ??= $"{node.Key}, which uses {node.Unknown}";
                }

                if (node.FindsMvcTypes != null && !foundMvcTypes)
                {
                    foundMvcTypes = true;
                    if (mvcTypes == null || touched.MayLoseMvcTypes)
                    {
                        unknown ??= $"{node.Key}, which uses {node.FindsMvcTypes}";
                    }

                    foreach (var key in mvcTypes ?? [])
                    {
                        Push(_members[key]);
                    }
                }

                if (node.ListsTypes != null)
                {
                    listsTypes ??= $"{node.Key}, which uses {node.ListsTypes}";
                }

                usesFound |= node.UsesFound;
                readsAttributes |= node.ReadsAttributes;
                if (listsTypes != null && readsAttributes && !foundAttributes)
                {
                    foundAttributes = true;
                    foreach (var attribute in _attributeTypes)
                    {
                        Name(attribute);
                    }
                }

                var finds = _findsMembers || node.FindsMembers;
                var invokes = _invokesMembers || node.InvokesMembers;
                if (finds && (finds != _findsMembers || invokes != _invokesMembers))
                {
                    for (var i = 0; i < _liveTypes.Count; i++)
                    {
                        Name(_liveTypes[i], !invokes);
                    }
                }

                _findsMembers = finds;
                _invokesMembers = invokes;
                if (node.FindsFields && !_findsFields)
                {
                    _findsFields = true;
                    for (var i = 0; i < _liveTypes.Count; i++)
                    {
                        if (_membersChanged[_liveTypes[i]])
                        {
                            _typeHit ??= TypeName(_liveTypes[i]);
                        }
                    }
                }

                foreach (var call in node.Calls)
                {
                    Push(call);
                }

                foreach (var type in node.Asks)
                {
                    if (type == _anyLibraryType)
                    {
                        foreach (var library in _libraryTypes)
                        {
                            Use(library);
                        }
                    }
                    else
                    {
                        Use(type);
                    }
                }

                foreach (var type in node.Creates)
                {
                    Live(type);
                }

                foreach (var type in node.Names)
                {
                    Name(type);
                }

                foreach (var slot in node.Dispatches)
                {
                    if (_dispatched[slot] == _run)
                    {
                        continue;
                    }

                    _dispatched[slot] = _run;
                    foreach (var (type, members) in _implementations[slot] ?? [])
                    {
                        if (_live[type] == _run)
                        {
                            PushAll(members);
                        }
                    }
                }
            }

            if (listsTypes != null && (usesFound || !KeepsTypes(changed, touched, _findsMembers || _findsFields)))
            {
                unknown ??= listsTypes;
            }

            return _typeHit != null ? (_typeHit, null) : (null, unknown);
        }

        /// <summary>Whether every change is an edit of a method body that leaves the types of the assembly as they are.</summary>
        /// <param name="readsMembers">Whether code looks up members, also of the types that the compiler writes for a lambda or an iterator.</param>
        private static bool KeepsTypes(IReadOnlySet<string> changed, Touched touched, bool readsMembers) =>
            !touched.AddsOrRemoves && !touched.MayHaveDropped && touched.Types.Count == 0 && touched.Members.Count == 0 && touched.MembersChanged.Count == 0 &&
            touched.InterfaceMembersAdded.Count == 0 && changed.All(key => touched.KeepsTypes.TryGetValue(key, out var writesTypes) && !(writesTypes && readsMembers));

        private void Push(int member)
        {
            if (member >= 0 && _seen[member] != _run)
            {
                _seen[member] = _run;
                _pending.Push(member);
            }
        }

        private void PushAll(int[] members)
        {
            foreach (var member in members)
            {
                Push(member);
            }
        }

        // Code asks for the type, so what a module initializer registered for it can run.
        private void Use(int type)
        {
            if (_used[type] == _run)
            {
                return;
            }

            _used[type] = _run;
            if (_waitingDropped.TryGetValue(type, out var droppedBy))
            {
                _typeHit ??= droppedBy;
            }

            if (_waiting.Remove(type, out var registered))
            {
                foreach (var members in registered)
                {
                    PushAll(members);
                }
            }
        }

        // A syntactic name from the merge base. It may omit an enclosing or imported namespace (Widget, Models.Widget for
        // Lib.Models.Widget), and a closed generic names its declaration with other type arguments (Box<int> for Lib.Box<T>):
        // both match by the shape of the name, which keeps each type argument list's arity only. The spelling alone does not say
        // which of several such types the statement named (a global Box, or Lib.Box inside namespace Lib), so every type it can
        // name is a candidate.
        private IEnumerable<int> ResolveDroppedTypes(string name)
        {
            var shape = GenericShape(name);
            _typesByShape ??= _types.GroupBy(pair => GenericShape(pair.Key), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(pair => pair.Value).ToArray(), StringComparer.Ordinal);
            var found = new HashSet<int>();
            if (_types.TryGetValue(name, out var exact))
            {
                found.Add(exact);
            }

            if (_typesByShape.TryGetValue(shape, out var same))
            {
                found.UnionWith(same);
            }

            var suffix = "." + shape;
            foreach (var (key, ids) in _typesByShape)
            {
                if (key.EndsWith(suffix, StringComparison.Ordinal))
                {
                    found.UnionWith(ids);
                }
            }

            return found;
        }

        private Dictionary<string, int[]>? _typesByShape;

        // Lib.Outer<int>.Inner<A, B<C>> becomes Lib.Outer<>.Inner<,>.
        internal static string GenericShape(string name)
        {
            if (!name.Contains('<', StringComparison.Ordinal))
            {
                return name;
            }

            var builder = new System.Text.StringBuilder(name.Length);
            var depth = 0;
            // Commas of a tuple, (int, string), or of an array rank, int[,], inside a type argument do not separate type arguments.
            var nested = 0;
            foreach (var c in name)
            {
                switch (c)
                {
                    case '(' or '[' when depth > 0:
                        nested++;
                        break;
                    case ')' or ']' when depth > 0:
                        nested--;
                        break;
                    case '<':
                        if (depth++ == 0)
                        {
                            builder.Append('<');
                        }

                        break;
                    case '>':
                        if (--depth == 0)
                        {
                            builder.Append('>');
                        }

                        break;
                    case ',' when depth == 1 && nested == 0:
                        builder.Append(',');
                        break;
                    case ' ':
                        break;
                    default:
                        if (depth == 0)
                        {
                            builder.Append(c);
                        }

                        break;
                }
            }

            return builder.ToString();
        }

        // An instance can exist, so calls can dispatch to it.
        private void Live(int type)
        {
            if (_live[type] == _run)
            {
                return;
            }

            _live[type] = _run;
            if (_touchedTypes[type])
            {
                _typeHit ??= TypeName(type);
            }

            Use(type);
            _liveTypes.Add(type);
            if (_findsMembers)
            {
                Name(type, !_invokesMembers);
            }
            else if (_findsFields && _membersChanged[type])
            {
                _typeHit ??= TypeName(type);
            }

            if (_typeNodes[type] is not { } node)
            {
                return;
            }

            PushAll(node.Callbacks);
            foreach (var (slot, members) in node.Implements)
            {
                if (_dispatched[slot] == _run)
                {
                    PushAll(members);
                }
            }

            foreach (var parent in node.Bases)
            {
                Live(parent);
            }
        }

        // A container, serializer or other framework received the type.
        /// <param name="lookup">
        /// Only a lookup of the members of an instance, such as GetType().GetMembers(). Its tests are left out: TUnit runs each
        /// one as a test of its own, and the test class is one of the types that every test creates.
        /// </param>
        private void Name(int type, bool lookup = false)
        {
            var first = _named[type] != _run;
            var tests = !lookup && _namedTests[type] != _run;
            if (!first && !tests)
            {
                return;
            }

            _named[type] = _run;
            if (tests)
            {
                _namedTests[type] = _run;
            }

            if (first)
            {
                if (_removed.TryGetValue(type, out var removed))
                {
                    _typeHit ??= removed;
                }

                if (_membersChanged[type])
                {
                    _typeHit ??= TypeName(type);
                }

                // Whoever received the type can look for the types nested in it.
                if (_touchedInside.TryGetValue(type, out var inside))
                {
                    _typeHit ??= inside;
                }

                Live(type);
            }

            if (_typeNodes[type] is not { } node)
            {
                return;
            }

            if (first)
            {
                PushAll(node.Members);
                if (!tests)
                {
                    // A lookup that leaves the tests out can still read their attributes, which constructs them.
                    foreach (var test in node.Tests)
                    {
                        foreach (var attribute in _nodes[test]?.Attributes ?? [])
                        {
                            Name(attribute);
                        }
                    }
                }
            }

            if (tests)
            {
                PushAll(node.Tests);
            }

            foreach (var related in node.ValueTypes.Concat(node.Bases))
            {
                Name(related, lookup);
            }
        }
    }

    /// <param name="generated">Paths of the files that source generators produced.</param>
    /// <param name="external">Assemblies of referenced projects outside the repository. They are not indexed, so they count as libraries.</param>
    internal static Part Index(SemanticModel model, CancellationToken token = default, IReadOnlySet<string>? generated = null, IReadOnlySet<string>? external = null)
    {
        var part = new Part();
        // TUnit's generated sources call every test from a module initializer. Attributes already describe those calls.
        if (generated?.Contains(model.SyntaxTree.FilePath) != true || !IsGeneratedByTUnit(model.SyntaxTree.FilePath))
        {
            new Walker(model, part, token, external).Run();
        }

        return part;
    }

    /// <summary>
    /// Whether the generated code names every type that it depends on, or only depends on the member it implements.
    /// Others can collect types, so an edit can change their output without a trace. The OpenAPI generator of ASP.NET Core
    /// copies documentation comments, for example.
    /// </summary>
    internal static bool NamesItsInputs(string path) => path.Split('/', '\\') is [.., "System.Text.RegularExpressions.Generator" or
        "System.Text.Json.SourceGeneration" or "Microsoft.Extensions.Logging.Generators" or
        "Microsoft.Interop.LibraryImportGenerator" or "Microsoft.Interop.ComInterfaceGenerator" or
        "Microsoft.Interop.JavaScript.JSImportGenerator" or "Microsoft.Interop.SourceGeneration" or
        "TUnit.Core.SourceGenerator" or "TUnit.Assertions.SourceGenerator" or "TUnit.Assertions.Should.SourceGenerator" or "TUnit.Mocks.SourceGenerator", _, _];

    internal static IEnumerable<string> DeclaredMembers(SemanticModel model, CancellationToken token)
    {
        var root = model.SyntaxTree.GetRoot(token);
        var members = root.DescendantNodes()
            .Where(node => node is BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax })
            .Select(node => model.GetDeclaredSymbol(node, token)).OfType<ISymbol>().Where(symbol => symbol.ContainingType != null).Select(SourceImpact.Key);

        // Top-level statements declare the synthesized entry point (Program.<Main>$) without a method declaration.
        return root is CompilationUnitSyntax unit && unit.Members.Any(SyntaxKind.GlobalStatement) &&
            model.GetDeclaredSymbol(unit, token) is { ContainingType: not null } entry
            ? members.Append(SourceImpact.Key(entry))
            : members;
    }

    /// <summary>Whether code of the file leaves out an argument that the compiler fills in from where the call is, such as a line number.</summary>
    /// The code that can make a call, as SourceImpact.ResolveCallerLines finds it in source files, including the calls that C# makes without
    /// naming them: the Add of a collection, the appends of an interpolated string handler and the methods of a query.
    internal static bool PassesCallerInfo(SemanticModel model, CancellationToken token) => model.SyntaxTree.GetRoot(token).DescendantNodes()
        .Where(node => node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax
            or ElementAccessExpressionSyntax or ElementBindingExpressionSyntax or AttributeSyntax or CollectionExpressionSyntax or ImplicitElementAccessSyntax
            or InterpolatedStringExpressionSyntax or QueryExpressionSyntax)
        .Any(node => model.GetOperation(node, token) is { } operation && Walker.PassesCallerInfo(operation));

    /// <summary>
    /// The types that generated code declares. Their declarations can depend on something else too, such as the values
    /// of an enum, an attribute or a base list.
    /// </summary>
    internal static IEnumerable<string> DeclaredTypes(SyntaxNode root) => root.DescendantNodes().Where(TypeChanges.IsType).Select(TypeChanges.Key);

    // Generated files are at <generator assembly>/<generator type>/<name>.g.cs.
    private static bool IsGeneratedByTUnit(string path) => path.EndsWith(".g.cs", StringComparison.Ordinal) &&
        path.Split('/', '\\') is [.., "TUnit.Core.SourceGenerator", var generator, _] &&
        generator.StartsWith("TUnit.Core.SourceGenerator.", StringComparison.Ordinal);

    private sealed class Walker(SemanticModel model, Part part, CancellationToken token, IReadOnlySet<string>? external)
    {
        // Compiler patterns can call these on an instance without an expression that names them.
        private static readonly HashSet<string> ImplicitMembers =
            new(SourceImpact.PatternMembers, StringComparer.Ordinal) { "Length", "Count", "this[]", "PrintMembers", "EqualityContract" };

        private readonly Dictionary<INamedTypeSymbol, string?> _keys = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ITypeSymbol, string?> _libraryKeys = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ISymbol, string> _resourceBaseNames = new(SymbolEqualityComparer.Default);
        // While a module initializer is read: the types of the repository whose creation its registrations take to run no code.
        private HashSet<string>? _eager;

        private static string TypeKey(INamedTypeSymbol type) => type.OriginalDefinition.ToDisplayString(SourceImpact.KeyFormat);
        private static string Key(ISymbol symbol) => SourceImpact.Key(symbol);
        // Code of a project outside the repository has source locations, but no index, so calls into it would lead nowhere.
        private bool InSource(ISymbol symbol) => symbol.OriginalDefinition.Locations.Any(location => location.IsInSource) &&
            external?.Contains(symbol.OriginalDefinition.ContainingAssembly?.Name ?? "") != true;
        private static bool IsNamed(ITypeSymbol? type, string name) => type?.OriginalDefinition.ToDisplayString().Split('<')[0] == name;

        internal void Run()
        {
            var root = model.SyntaxTree.GetRoot(token);
            foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(declaration, token) is INamedTypeSymbol type)
                {
                    AddType(type);
                }
            }

            foreach (var declaration in root.DescendantNodes().Where(TypeChanges.IsType))
            {
                if (model.GetDeclaredSymbol(declaration, token) is INamedTypeSymbol type)
                {
                    AddDeclaration(part.Type(TypeKey(type)), type, declaration);
                }
            }

            // A primary constructor is the base call when there is one, and otherwise its parameter list, whose attributes can name data sources.
            foreach (var member in root.DescendantNodes().Where(node => node is BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or
                AccessorDeclarationSyntax or PrimaryConstructorBaseTypeSyntax or VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax } ||
                node is ParameterListSyntax { Parent: TypeDeclarationSyntax declaration } && declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().Any() != true))
            {
                token.ThrowIfCancellationRequested();
                var symbol = member is PrimaryConstructorBaseTypeSyntax or ParameterListSyntax
                    ? member.FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } owner ? PrimaryConstructor(owner) : null
                    : model.GetDeclaredSymbol(member, token);
                if (symbol is { ContainingType: not null })
                {
                    AddMember(symbol, member);
                }
            }

            if (root is not CompilationUnitSyntax unit)
            {
                return;
            }

            // Top-level statements form the entry point.
            if (unit.Members.Any(SyntaxKind.GlobalStatement) && model.GetDeclaredSymbol(unit, token) is { ContainingType: { } program } main)
            {
                var mainKey = Key(main);
                var programKey = TypeKey(program);
                part.Type(programKey).Members.Add(mainKey);
                var mainMember = part.Member(mainKey);
                AddUses(mainMember.Uses, program);
                mainMember.Calls.Add(programKey + "::.cctor");
                foreach (var statement in unit.Members.OfType<GlobalStatementSyntax>())
                {
                    AddCode(mainMember, statement);
                }

                // A test host runs its own top-level statements before every test, though no test calls them. Every top-level entry
                // point has the key Program::<Main>$, which merges across projects, so the host's also gets a key of its assembly,
                // which only its own tests start from (see Follow).
                if (IsTestHost(model.Compilation))
                {
                    var entry = part.Member(EntryPointKey(model.Compilation.AssemblyName));
                    AddUses(entry.Uses, program);
                    entry.Calls.Add(programKey + "::.cctor");
                    foreach (var statement in unit.Members.OfType<GlobalStatementSyntax>())
                    {
                        AddCode(entry, statement);
                    }
                }
            }

            // The framework creates assembly attributes before any test runs.
            if (unit.AttributeLists.Count > 0)
            {
                var key = AssemblyAttributes + model.Compilation.AssemblyName;
                part.Startup.Add(key);
                var assembly = part.Member(key);
                AddAttributes(assembly, model.Compilation.Assembly.GetAttributes(), null);
                // Only a name that the attributes mention can bind them differently. An attribute can leave out its suffix.
                var mentions = assembly.Mentions ??= [];
                foreach (var name in unit.AttributeLists.SelectMany(list => list.DescendantNodes()).OfType<SimpleNameSyntax>())
                {
                    mentions.Add(name.Identifier.ValueText);
                    if (name.FirstAncestorOrSelf<AttributeSyntax>() is { } attribute && attribute.Name.DescendantNodesAndSelf().Contains(name))
                    {
                        mentions.Add(name.Identifier.ValueText + "Attribute");
                    }

                    // An alias, also a global one in another file, binds through the names of its target.
                    if (model.GetAliasInfo(name, token) is { } alias)
                    {
                        var targets = alias.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(token)).OfType<UsingDirectiveSyntax>().ToArray();
                        if (targets.Length == 0)
                        {
                            assembly.Mentions = null;
                            break;
                        }

                        mentions.UnionWith(targets.SelectMany(target => target.NamespaceOrType?.DescendantNodesAndSelf().OfType<SimpleNameSyntax>() ?? [])
                            .Select(target => target.Identifier.ValueText));
                    }
                }
            }
        }

        private IMethodSymbol? PrimaryConstructor(TypeDeclarationSyntax owner) => model.GetDeclaredSymbol(owner, token)?.InstanceConstructors
            .FirstOrDefault(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(token) == owner));

        private void AddDeclaration(Type node, INamedTypeSymbol type, SyntaxNode declaration)
        {
            node.IsInterface = type.TypeKind == TypeKind.Interface;
            foreach (var parent in (declaration as BaseTypeDeclarationSyntax)?.BaseList?.Types.Select(parent => parent.Type) ?? [])
            {
                node.Parents.UnionWith(TypeChanges.WrittenNames(parent));
                if (model.GetTypeInfo(parent, token).Type is { } bound)
                {
                    node.Parents.Add(bound.MetadataName);
                }
            }

            AddUses(node.Uses, type.BaseType);
            foreach (var iface in type.Interfaces)
            {
                if (InSource(iface))
                {
                    (node.Interfaces ??= new(StringComparer.Ordinal)).Add(TypeKey(iface));
                }

                AddUses(node.Uses, iface);
            }

            foreach (var used in type.TypeParameters.SelectMany(parameter => parameter.ConstraintTypes))
            {
                AddUses(node.Uses, used);
            }

            // A delegate is all signature. The values of an enum can come from constants of other types.
            AddUses(node.Uses, declaration is EnumDeclarationSyntax or DelegateDeclarationSyntax ? declaration : null);
            foreach (var used in type.DelegateInvokeMethod is { } invoke ? invoke.Parameters.Select(parameter => parameter.Type).Append(invoke.ReturnType) : [])
            {
                AddUses(node.Uses, used);
                AddNames(node.ValueTypes, [used]);
            }

            // Reflection on the type can create these attributes. AddType covers the attributes of the other types themselves.
            var attributes = type.TypeParameters.SelectMany(parameter => parameter.GetAttributes());
            if (declaration is EnumDeclarationSyntax or DelegateDeclarationSyntax)
            {
                attributes = attributes.Concat(type.GetAttributes()).Concat(type.GetMembers().OfType<IFieldSymbol>().SelectMany(field => field.GetAttributes()))
                    .Concat(type.DelegateInvokeMethod is { } signature
                        ? signature.GetReturnTypeAttributes().Concat(signature.Parameters.SelectMany(parameter => parameter.GetAttributes())) : []);
            }

            if (attributes.ToArray() is { Length: > 0 } created)
            {
                var key = TypeKey(type) + "::.attributes";
                node.Members.Add(key);
                AddAttributes(part.Member(key), created, type);
            }

            // The arguments of an attribute can come from constants too.
            if (declaration is BaseTypeDeclarationSyntax { AttributeLists: var lists })
            {
                foreach (var list in lists.Concat((declaration as TypeDeclarationSyntax)?.TypeParameterList?.Parameters.SelectMany(parameter => parameter.AttributeLists) ?? []))
                {
                    AddUses(node.Uses, list);
                }
            }
        }

        private void AddUses(HashSet<string> uses, SyntaxNode? code)
        {
            foreach (var expression in code?.DescendantNodes().OfType<ExpressionSyntax>() ?? [])
            {
                AddUses(uses, model.GetTypeInfo(expression, token).Type);
                AddUses(uses, model.GetSymbolInfo(expression, token).Symbol?.ContainingType);
            }
        }

        private void AddUses(HashSet<string> uses, ITypeSymbol? type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    AddUses(uses, array.ElementType);
                    break;
                case IPointerTypeSymbol pointer:
                    AddUses(uses, pointer.PointedAtType);
                    break;
                case IFunctionPointerTypeSymbol { Signature: var signature }:
                    AddUses(uses, signature.ReturnType);
                    foreach (var parameter in signature.Parameters)
                    {
                        AddUses(uses, parameter.Type);
                    }

                    break;
                case INamedTypeSymbol named:
                    // The members of an extension block belong to its class.
                    while (named is { IsExtension: true, ContainingType: { } container })
                    {
                        named = container;
                    }

                    // Asked for every expression, and writing the key is slow.
                    if (!_keys.TryGetValue(named.OriginalDefinition, out var key))
                    {
                        _keys.Add(named.OriginalDefinition, key = InSource(named) ? TypeKey(named) : null);
                    }

                    if (key != null)
                    {
                        uses.Add(key);
                    }

                    foreach (var argument in AllTypeArguments(named))
                    {
                        if (argument is not ITypeParameterSymbol)
                        {
                            AddUses(uses, argument);
                        }
                    }

                    break;
            }
        }

        private void AddType(INamedTypeSymbol type)
        {
            var key = TypeKey(type);
            var node = part.Type(key);
            var initializers = part.Member(key + "::.initializers");
            if (type.BaseType is { } parent)
            {
                // A generic base class like Hub<IClient> cannot instantiate an interface type argument; calls through
                // Clients.All.B(...) bind directly to IClient::B (#8199). Keep non-interface type arguments such as Marker in Outer<Marker>.
                AddNames(initializers.Names, AllTypeArguments(parent), skipInterfaces: true);
                if (InSource(parent))
                {
                    node.Bases.Add(TypeKey(parent));
                }
            }

            AddAttributes(initializers, type.GetAttributes(), type);
            if (HasDataSource(type))
            {
                AddNames(initializers.Names, type.InstanceConstructors.SelectMany(constructor => constructor.Parameters).Select(parameter => parameter.Type));
            }

            if (StartsApplication(type))
            {
                initializers.Unknown ??= "an application started by the test";
            }

            if (ConfiguresEntity(type))
            {
                part.ModelConfigurations.Add(key);
                // Base types from a compiled reference have no other link, and Entity Framework runs their code too. A base class can
                // supply Configure without the interface, so a type that derives from it is not always a configuration.
                for (var current = type.BaseType; current != null; current = current.BaseType)
                {
                    part.ModelConfigurationBases.Add(TypeKey(current));
                }

                part.ModelConfigurationBases.UnionWith(type.AllInterfaces.Where(ConfiguresEntity).Select(TypeKey));
            }

            if (ExtendsMvc(type))
            {
                initializers.Unknown ??= "its own rules for the types that MVC finds";
            }

            if (IsMvcType(type))
            {
                AddMvcType(type, key);
            }

            static bool ConfiguresEntity(INamedTypeSymbol type) =>
                type.AllInterfaces.Any(contract => IsNamed(contract, "Microsoft.EntityFrameworkCore.IEntityTypeConfiguration"));

            foreach (var constructor in type.InstanceConstructors)
            {
                node.Members.Add(Key(constructor));
                var calls = part.Member(Key(constructor)).Calls;
                calls.Add(key + "::.cctor");
                calls.Add(key + "::.initializers");
                if (type.BaseType is { } source && InSource(source))
                {
                    calls.Add(TypeKey(source) + "::.ctor");
                }
            }

            foreach (var member in type.GetMembers().Where(member => member is IMethodSymbol or IPropertySymbol or IEventSymbol or IFieldSymbol { IsConst: false }))
            {
                // The static constructor of a struct also runs before its first instance method.
                if ((member.IsStatic || type.IsValueType && member is not IFieldSymbol) && member is not IMethodSymbol { MethodKind: MethodKind.StaticConstructor })
                {
                    part.Member(Key(member)).Calls.Add(key + "::.cctor");
                }

                if (member is IFieldSymbol field)
                {
                    // Serializers use public fields, and others only with an attribute.
                    if (field.DeclaredAccessibility == Accessibility.Public || field.GetAttributes().Length > 0)
                    {
                        AddNames(node.ValueTypes, [field.Type]);
                    }

                    continue;
                }

                node.Members.Add(Key(member));
                if (member is IMethodSymbol && member.GetAttributes().Any(attribute => SourceImpact.Test(attribute.AttributeClass)))
                {
                    node.Tests.Add(Key(member));
                }

                if (member is IPropertySymbol property)
                {
                    AddNames(node.ValueTypes, [property.Type]);
                }

                if (member is IMethodSymbol { MethodKind: MethodKind.Conversion })
                {
                    if (!node.Implements.TryGetValue(Conversions, out var conversions))
                    {
                        node.Implements.Add(Conversions, conversions = []);
                    }

                    conversions.Add(Key(member));
                }

                if (member is IMethodSymbol { MethodKind: MethodKind.Destructor } || ImplicitMembers.Contains(SourceImpact.MemberName(member.Name)))
                {
                    node.Callbacks.Add(Key(member));
                }

                if (member.IsVirtual || member.IsAbstract || member.IsOverride)
                {
                    // An interface call can land on a virtual member, so running it can also run its overrides.
                    part.Member(Key(member)).Dispatches.Add(Key(member));
                }

                for (var slot = Overridden(member); slot != null; slot = Overridden(slot))
                {
                    AddImplementation(node, slot, member);
                }
            }

            foreach (var slot in type.AllInterfaces.SelectMany(contract => contract.GetMembers()))
            {
                var implementation = type.FindImplementationForInterfaceMember(slot);
                if (implementation != null && InSource(implementation))
                {
                    AddImplementation(node, slot, implementation);
                }

                if (type.TypeKind != TypeKind.Interface && slot is IMethodSymbol &&
                    !SymbolEqualityComparer.Default.Equals(implementation?.ContainingType, type))
                {
                    (node.Defaults ??= new(StringComparer.Ordinal)).Add(slot.Name);
                }
            }

            static ISymbol? Overridden(ISymbol member) => member switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                IEventSymbol @event => @event.OverriddenEvent,
                _ => null
            };

            void AddImplementation(Type node, ISymbol slot, ISymbol member)
            {
                if (!InSource(slot))
                {
                    node.Callbacks.Add(Key(member));
                    return;
                }

                if (!node.Implements.TryGetValue(Key(slot), out var members))
                {
                    node.Implements.Add(Key(slot), members = []);
                }

                members.Add(Key(member));
            }
        }

        // MVC creates these and runs their actions, whose parameters it creates from the request and whose results it writes.
        private void AddMvcType(INamedTypeSymbol type, string key)
        {
            var found = key + "::.mvc";
            (part.MvcTypes ?? throw new InvalidOperationException("A part of the index lists its MVC types.")).Add(found);
            var names = part.Member(found).Names;
            AddNames(names, [type]);
            foreach (var method in Bases(type).SelectMany(current => current.GetMembers()).OfType<IMethodSymbol>())
            {
                AddNames(names, method.Parameters.Select(parameter => parameter.Type).Append(method.ReturnType));
            }
        }

        // As MVC and Razor decide it: a public class that can be created, by its name, attribute or base type.
        private static bool IsMvcType(INamedTypeSymbol type)
        {
            if (type is not { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false })
            {
                return false;
            }

            return type.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) || type.Name.EndsWith("ViewComponent", StringComparison.OrdinalIgnoreCase) ||
                Bases(type).Any(current => IsNamed(current, "Microsoft.AspNetCore.Mvc.ControllerBase") || IsNamed(current, "Microsoft.AspNetCore.Mvc.RazorPages.PageModel") ||
                    IsNamed(current, "Microsoft.AspNetCore.Mvc.Razor.RazorPageBase") || current.GetAttributes().Any(attribute => attribute.AttributeClass is { } applied &&
                        Bases(applied).Any(candidate => IsNamed(candidate, "Microsoft.AspNetCore.Mvc.ControllerAttribute") ||
                            IsNamed(candidate, "Microsoft.AspNetCore.Mvc.ViewComponentAttribute") ||
                            IsNamed(candidate, "Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure.PageModelAttribute")))) ||
                type.AllInterfaces.Any(contract => IsNamed(contract, "Microsoft.AspNetCore.Components.IComponent") ||
                    IsNamed(contract, "Microsoft.AspNetCore.Razor.TagHelpers.ITagHelper") || IsNamed(contract, "Microsoft.AspNetCore.Razor.TagHelpers.ITagHelperComponent"));
        }

        // Code of its own can make MVC find any type, or add controllers and actions to what it found.
        private static bool ExtendsMvc(INamedTypeSymbol type) =>
            type.AllInterfaces.Any(contract => IsNamed(contract, "Microsoft.AspNetCore.Mvc.ApplicationParts.IApplicationFeatureProvider") ||
                IsNamed(contract, "Microsoft.AspNetCore.Mvc.ApplicationModels.IApplicationModelConvention")) ||
            Bases(type).Any(current => IsNamed(current, "Microsoft.AspNetCore.Mvc.ApplicationParts.ApplicationPart") ||
                IsNamed(current, "Microsoft.AspNetCore.Mvc.ApplicationParts.ApplicationPartFactory"));

        private void AddMember(ISymbol symbol, SyntaxNode syntax)
        {
            var key = Key(symbol);
            var member = part.Member(key);
            var owner = TypeKey(symbol.ContainingType);
            AddUses(member.Uses, symbol.ContainingType);
            foreach (var attributes in (syntax is VariableDeclaratorSyntax ? syntax.Parent!.Parent! : syntax).DescendantNodes().OfType<AttributeListSyntax>())
            {
                AddUses(member.Uses, attributes);
            }

            if (symbol is IMethodSymbol { AssociatedSymbol: { } associated })
            {
                part.Member(Key(associated)).Calls.Add(key);
            }

            if (symbol is IFieldSymbol field)
            {
                // Constants never run at initialization time.
                if (!field.IsConst && (syntax is VariableDeclaratorSyntax { Initializer: not null } || HasDataSource(symbol)))
                {
                    part.Member(owner + (symbol.IsStatic ? "::.cctor" : "::.initializers")).Calls.Add(key);
                }

                // Reflection on the type can construct attributes declared on fields.
                if (field.GetAttributes().Length > 0)
                {
                    part.Type(owner).Members.Add(key);
                }

                var type = field.Type;
                AddNames(member.Names, HasDataSource(symbol) ? [type] : type is INamedTypeSymbol named ? named.TypeArguments : []);
            }
            else if (symbol is IPropertySymbol property)
            {
                // Data source attributes and initializers on a property apply to each instance (or type if static).
                if (syntax is PropertyDeclarationSyntax { Initializer: not null } || HasDataSource(symbol))
                {
                    part.Member(owner + (symbol.IsStatic ? "::.cctor" : "::.initializers")).Calls.Add(key);
                }

                var type = property.Type;
                AddNames(member.Names, HasDataSource(symbol) ? [type] : type is INamedTypeSymbol named ? named.TypeArguments : []);
            }
            else if (symbol is IEventSymbol && syntax is VariableDeclaratorSyntax { Initializer: not null })
            {
                part.Member(owner + (symbol.IsStatic ? "::.cctor" : "::.initializers")).Calls.Add(key);
            }

            AddAttributes(member, symbol.GetAttributes(), symbol.ContainingType);
            if (symbol is IPropertySymbol indexer)
            {
                AddAttributes(member, indexer.Parameters.SelectMany(parameter => parameter.GetAttributes()), symbol.ContainingType);
            }

            if (symbol is IMethodSymbol method)
            {
                AddAttributes(member, method.GetReturnTypeAttributes().Concat(method.TypeParameters.SelectMany(parameter => parameter.GetAttributes())), symbol.ContainingType);
                foreach (var parameter in method.Parameters)
                {
                    AddAttributes(member, parameter.GetAttributes(), symbol.ContainingType);
                    if (HasDataSource(method) || HasDataSource(parameter))
                    {
                        AddNames(member.Names, [parameter.Type]);
                    }
                }

                AddHooks(method, key, owner);
                AddBuilder(member, method);
                if (method.GetAttributes().Any(attribute => IsNamed(attribute.AttributeClass, "System.Runtime.CompilerServices.ModuleInitializerAttribute")))
                {
                    AddCode(member, syntax, key);
                    return;
                }
            }

            AddCode(member, syntax, dispatcher: key);
        }

        // An argument that the compiler fills in from where the call is, such as a [CallerLineNumber] one: the comparison of the text of
        // code with that of the merge base cannot see it change.
        internal static bool PassesCallerInfo(IOperation operation) => operation.DescendantsAndSelf().Any(nested =>
            (nested switch
            {
                IInvocationOperation invocation => invocation.Arguments,
                IObjectCreationOperation creation => creation.Arguments,
                IPropertyReferenceOperation indexer => indexer.Arguments,
                _ => []
            }).Any(argument => argument.ArgumentKind == ArgumentKind.DefaultValue && argument.Parameter is { } parameter && TakesCallerInfo(parameter)) ||
            nested is ICollectionExpressionOperation collection && CollectsWithCallerInfo(collection));

        // A collection expression calls its builder, or its constructor and Add, without arguments of its own, so any such parameter is
        // left out. An Add that no type of the hierarchy declares is an extension method, which the operation does not name.
        private static bool CollectsWithCallerInfo(ICollectionExpressionOperation collection)
        {
            if (collection.ConstructMethod is not IMethodSymbol construct)
            {
                // An array, a span, an interface or a type parameter, which C# fills without calling code of the repository.
                return false;
            }

            if (construct.Parameters.Any(TakesCallerInfo) || construct.MethodKind != MethodKind.Constructor)
            {
                return construct.Parameters.Any(TakesCallerInfo);
            }

            if (collection.SemanticModel is not { } model)
            {
                return true;
            }

            // Only an Add that the code of the collection expression can call: a private one leaves the element to an extension Add.
            var within = model.GetEnclosingSymbol(collection.Syntax.SpanStart) is { } enclosing
                ? enclosing as INamedTypeSymbol ?? enclosing.ContainingType ?? (ISymbol)model.Compilation.Assembly
                : model.Compilation.Assembly;
            var adds = new List<IMethodSymbol>();
            for (var type = collection.Type as INamedTypeSymbol; type != null; type = type.BaseType)
            {
                adds.AddRange(type.GetMembers("Add").OfType<IMethodSymbol>().Where(add => !add.IsStatic &&
                    model.Compilation.IsSymbolAccessibleWithin(add, within, collection.Type)));
            }

            // An instance Add that cannot take an element leaves it to an extension Add. A ref or out parameter takes no value, and a value
            // converts as an expression: 1 fills a List<byte> and null a List<string>.
            return adds.Count == 0 || adds.Any(add => add.Parameters.Any(TakesCallerInfo)) ||
                collection.Elements.Any(element => !adds.Any(add => add.Parameters.Length > 0 && add.Parameters[0].RefKind is RefKind.None or RefKind.In &&
                    add.Parameters.Skip(1).All(parameter => parameter.IsOptional) && Takes(model, element, add.Parameters[0].Type)));

            static bool Takes(SemanticModel model, IOperation element, ITypeSymbol parameter) => element switch
            {
                ISpreadOperation { ElementType: { } type } => model.Compilation.HasImplicitConversion(type, parameter),
                ISpreadOperation => false,
                _ => (element is IConversionOperation { IsImplicit: true } conversion ? conversion.Operand : element).Syntax is ExpressionSyntax value &&
                    model.ClassifyConversion(value, parameter).IsImplicit
            };
        }

        private static bool TakesCallerInfo(IParameterSymbol parameter) => parameter.GetAttributes().Any(attribute =>
            IsNamed(attribute.AttributeClass, "System.Runtime.CompilerServices.CallerLineNumberAttribute") ||
            IsNamed(attribute.AttributeClass, "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute") ||
            // A #line directive around it can change the file, which the comparison of statements does not see.
            IsNamed(attribute.AttributeClass, "System.Runtime.CompilerServices.CallerFilePathAttribute"));

        /// <summary>
        /// The types that a call registers code for, when it only hands a library that code to keep for later: a library method named
        /// Register, as those of TUnit.Mocks are, given method groups, lambdas, types and constants. The library keeps them for code
        /// that asks for those types. Empty when it names only types of libraries. Null when the call can run code of the repository
        /// now: a framework method, such as Array.ForEach or Activator.CreateInstance, another library method, or a receiver,
        /// argument or array size that is computed.
        /// </summary>
        private string[]? Registered(InvocationExpressionSyntax call)
        {
            if (model.GetSymbolInfo(call, token).Symbol is not IMethodSymbol method || InSource(method) || InSystem(method) ||
                !method.Name.StartsWith("Register", StringComparison.Ordinal) || !Inert(call.Expression) ||
                !call.ArgumentList.Arguments.All(argument => Deferred(argument.Expression, callbacks: true)))
            {
                return null;
            }

            var named = method.TypeArguments.Concat(AllTypeArguments(method.ContainingType))
                .Concat(call.ArgumentList.DescendantNodes().OfType<TypeOfExpressionSyntax>().Select(typeOf => model.GetTypeInfo(typeOf.Type, token).Type))
                .OfType<ITypeSymbol>().Where(type => type is not ITypeParameterSymbol).ToArray();
            // Empty for only types of libraries: see Registrations.
            return named.Length > 0 ? named.SelectMany(OwnTypes).Select(TypeKey).Distinct(StringComparer.Ordinal).ToArray() : null;

            // A type of the library closed over types of the repository, such as ILogger<Widget>, is only asked for by code that
            // names those types.
            IEnumerable<INamedTypeSymbol> OwnTypes(ITypeSymbol? type) => type switch
            {
                IArrayTypeSymbol array => OwnTypes(array.ElementType),
                INamedTypeSymbol named when InSource(named) => [named],
                INamedTypeSymbol named => AllTypeArguments(named).SelectMany(OwnTypes),
                _ => []
            };

            // A name that runs no code of the repository when it is evaluated: a type, a method, or a member of a library.
            bool Inert(ExpressionSyntax expression) => expression switch
            {
                IdentifierNameSyntax or GenericNameSyntax or PredefinedTypeSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax => Library(expression),
                MemberAccessExpressionSyntax access => Library(access) && Inert(access.Expression),
                _ => false
            };

            bool Library(ExpressionSyntax expression) => model.GetSymbolInfo(expression, token) is var info &&
                (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) switch
                {
                    INamespaceOrTypeSymbol or IMethodSymbol => true,
                    IFieldSymbol { ContainingType: var owner } => !InSource(owner),
                    IPropertySymbol { ContainingType: var owner, Parameters.Length: 0 } => !InSource(owner),
                    _ => false
                };

            bool OfRepository(ITypeSymbol? type) => type switch
            {
                IArrayTypeSymbol array => OfRepository(array.ElementType),
                INamedTypeSymbol named => InSource(named) || AllTypeArguments(named).Any(OfRepository),
                _ => false
            };

            static bool InSystem(IMethodSymbol method) => method.ContainingNamespace?.ToDisplayString() is { } space &&
                (space == "System" || space.StartsWith("System.", StringComparison.Ordinal));

            // Callbacks are kept by the registration, but a framework method that takes one can run it now. So does a user-defined
            // conversion of a value, such as an implicit operator that turns a literal into an option of the repository.
            // Callbacks and types are only kept by the registration itself: a framework method, such as Activator.CreateInstance, can
            // create the type now.
            bool Deferred(ExpressionSyntax expression, bool callbacks) => !model.GetConversion(expression, token).IsUserDefined && expression switch
            {
                AnonymousFunctionExpressionSyntax => callbacks,
                TypeOfExpressionSyntax => callbacks,
                LiteralExpressionSyntax or DefaultExpressionSyntax => true,
                MemberAccessExpressionSyntax { Expression: TypeOfExpressionSyntax, Name.Identifier.ValueText: "Name" or "FullName" or "AssemblyQualifiedName" } => true,
                ArrayCreationExpressionSyntax { Type.RankSpecifiers: var ranks, Initializer: var initializer } =>
                    ranks.SelectMany(rank => rank.Sizes).All(size => size is OmittedArraySizeExpressionSyntax or LiteralExpressionSyntax) &&
                    initializer?.Expressions.All(item => Deferred(item, callbacks)) != false,
                ImplicitArrayCreationExpressionSyntax { Initializer: var initializer } => initializer.Expressions.All(item => Deferred(item, callbacks)),
                // A collection of a type of the repository runs its constructor and Add, or its builder, now. Another collection can
                // call into its elements, such as GetHashCode in a HashSet, so those may not have types of the repository.
                CollectionExpressionSyntax collection => model.GetTypeInfo(collection, token).ConvertedType switch
                    {
                        IArrayTypeSymbol => true,
                        INamedTypeSymbol target => !InSource(target) && !collection.Elements.Any(element =>
                            element is ExpressionElementSyntax { Expression: var item } && OfRepository(model.GetTypeInfo(item, token).Type)),
                        _ => false
                    } &&
                    collection.Elements.All(element => element is ExpressionElementSyntax { Expression: var item } && Deferred(item, callbacks)),
                // Such as string.Join of the names of the types. A value of a type of the repository can run its code there, such as
                // ToString when string.Format formats it.
                InvocationExpressionSyntax nested => model.GetSymbolInfo(nested, token).Symbol is IMethodSymbol called && InFramework(called) && !InSource(called) &&
                    called.TypeArguments.Length == 0 && Inert(nested.Expression) && nested.ArgumentList.Arguments.All(argument =>
                        Deferred(argument.Expression, callbacks: false) && !HoldsRepository(argument.Expression)),
                // An object that a static field of the repository holds, such as the factory that a generator writes. Reading the field
                // runs only the initializers of its type, which must create objects and nothing else.
                IdentifierNameSyntax or MemberAccessExpressionSyntax when callbacks && model.GetSymbolInfo(expression, token).Symbol is IFieldSymbol field && InSource(field) =>
                    (expression is not MemberAccessExpressionSyntax access || Inert(access.Expression)) && field is { IsStatic: true, IsReadOnly: true } &&
                    !model.GetConversion(expression, token).IsUserDefined && CreatesOnly(field.ContainingType, []),
                // A method group, which the library can call later. Its receiver, as in new Factory().Create, runs now.
                IdentifierNameSyntax or GenericNameSyntax or MemberAccessExpressionSyntax => callbacks && Inert(expression) && model.GetSymbolInfo(expression, token) is var info &&
                    (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol { MethodKind: MethodKind.Ordinary },
                _ => false
            };

            // Whether initializing the type runs no code of the repository: no static constructor, and static fields and properties
            // that only hold constants or objects that are created the same way.
            bool CreatesOnly(INamedTypeSymbol type, HashSet<INamedTypeSymbol> seen)
            {
                if (!seen.Add(type.OriginalDefinition) || !InSource(type))
                {
                    return true;
                }

                _eager?.Add(TypeKey(type));

                return type.StaticConstructors.All(constructor => constructor.IsImplicitlyDeclared) &&
                    type.GetMembers().Where(member => member is { IsStatic: true } and (IFieldSymbol { IsConst: false } or IPropertySymbol or IEventSymbol))
                        .All(member => member.DeclaringSyntaxReferences.All(reference => reference.GetSyntax(token) switch
                        {
                            VariableDeclaratorSyntax { Initializer: var value } => Constructs(value?.Value, seen),
                            PropertyDeclarationSyntax { Initializer: var value } => Constructs(value?.Value, seen),
                            _ => true
                        }));
            }

            // A constant, or an object created without arguments whose type and constructors run no code of the repository.
            bool Constructs(ExpressionSyntax? value, HashSet<INamedTypeSymbol> seen)
            {
                if (value == null)
                {
                    return true;
                }

                // An implicit conversion of the repository runs its code, as in static readonly Options Default = 1.
                var semantic = model.Compilation.GetSemanticModel(value.SyntaxTree);
                if (semantic.GetConversion(value, token).IsUserDefined)
                {
                    return false;
                }

                if (value is LiteralExpressionSyntax or DefaultExpressionSyntax)
                {
                    return true;
                }

                if (value is not BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0, Initializer: null } creation ||
                    semantic.GetSymbolInfo(creation, token).Symbol is not IMethodSymbol { ContainingType: { } created } constructor)
                {
                    return false;
                }

                // The constructor that each type of the chain runs, as C# chose it.
                IMethodSymbol? called = Plain(constructor);
                for (var current = created; current != null; current = current.BaseType)
                {
                    // A library type: its constructor can call code of the repository through a type argument, or through an override
                    // that it calls. One whose constructor only calls the constructor of its base calls neither.
                    if (!InSource(current))
                    {
                        if (OfRepository(current) || called is not { Parameters.Length: 0 } || !LibraryConstructors.CallsOnlyBase(model.Compilation, current))
                        {
                            return false;
                        }

                        called = current.BaseType?.InstanceConstructors.FirstOrDefault(candidate => candidate.Parameters.Length == 0);
                        continue;
                    }

                    if (called == null || !CreatesOnly(current, seen) || !Empty(called) ||
                        current.GetMembers().Any(member => !member.IsStatic && member.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(token) is
                            VariableDeclaratorSyntax { Initializer: not null } or PropertyDeclarationSyntax { Initializer: not null })))
                    {
                        return false;
                    }

                    called = current.BaseType is { } next ? BaseConstructor(called, current, next) : null;
                }

                return true;

                // Null for a constructor whose omitted params collection is not an array: C# creates it first, which can run code.
                static IMethodSymbol? Plain(IMethodSymbol? constructor) =>
                    constructor?.Parameters.Any(parameter => parameter.IsParams && parameter.Type is not IArrayTypeSymbol) == true ? null : constructor;

                // The base constructor that this one runs: the one that base() binds to, or that C# picks without arguments, such as
                // one whose parameters are all optional when a private parameterless one is out of reach. Null when that is unclear.
                IMethodSymbol? BaseConstructor(IMethodSymbol constructor, INamedTypeSymbol type, INamedTypeSymbol next)
                {
                    if (constructor.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(token)).OfType<ConstructorDeclarationSyntax>()
                            .FirstOrDefault(declaration => declaration.Initializer != null) is { Initializer: { } initializer })
                    {
                        return Plain(model.Compilation.GetSemanticModel(initializer.SyntaxTree).GetSymbolInfo(initializer, token).Symbol as IMethodSymbol);
                    }

                    var candidates = next.InstanceConstructors.Where(candidate => model.Compilation.IsSymbolAccessibleWithin(candidate, type) &&
                        candidate.Parameters.All(parameter => parameter.IsOptional || parameter.IsParams)).ToArray();
                    var plain = candidates.Where(candidate => candidate.Parameters.Length == 0).ToArray();
                    return plain.Length == 1 ? plain[0] : plain.Length == 0 && candidates.Length == 1 ? Plain(candidates[0]) : null;
                }

                // A constructor without code, and without arguments for the base constructor.
                bool Empty(IMethodSymbol constructor) => constructor.IsImplicitlyDeclared ||
                    constructor.DeclaringSyntaxReferences.All(reference => reference.GetSyntax(token) is ConstructorDeclarationSyntax
                    {
                        // this() runs another constructor of the type, which can have code.
                        Body.Statements.Count: 0, ExpressionBody: null, Initializer: null or { ThisOrBaseKeyword.ValueText: "base", ArgumentList.Arguments.Count: 0 }
                    });
            }

            // A value of a type of the repository, or a collection that holds one, such as an object[] with a struct of the repository.
            bool HoldsRepository(ExpressionSyntax expression) => OfRepository(model.GetTypeInfo(expression, token).Type) || expression switch
            {
                ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.Any(HoldsRepository),
                ImplicitArrayCreationExpressionSyntax { Initializer: var initializer } => initializer.Expressions.Any(HoldsRepository),
                CollectionExpressionSyntax collection => collection.Elements.Any(element => element is ExpressionElementSyntax { Expression: var item } && HoldsRepository(item)),
                _ => false
            };
        }

        // The registrations of a module initializer get members of their own, keyed by the initializer.
        // A registration is a call, or a branch of a method that dispatches on a type.
        private void AddRegistration(Member initializer, string key, SyntaxNode code, string[] types)
        {
            var registration = key + "#" + code.SpanStart.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var member = part.Member(registration);
            // Also a call, creation or indexer in a callback that the registration hands over, which runs later with the value of now.
            member.Positional |= model.GetOperation(code, token) is { } operation && PassesCallerInfo(operation);
            if (code is ExpressionSyntax expression)
            {
                AddExpression(member, expression);
            }

            AddCode(member, code);
            foreach (var type in types)
            {
                if (!initializer.Registers.TryGetValue(type, out var members))
                {
                    initializer.Registers.Add(type, members = []);
                }

                members.Add(registration);
            }
        }

        /// <summary>
        /// The branches of a method that only picks what to return by the type it is given, such as the formatter factory that
        /// MessagePack generates: if (type == typeof(Summary)) return new SummaryFormatter(); for each type, then return null. A branch
        /// runs only for code that asks for its type, as a registration does. By the if statement, the types of its typeof. Null for
        /// any other method.
        /// </summary>
        private Dictionary<SyntaxNode, string[]>? Dispatches(SyntaxNode code)
        {
            if (code is not BaseMethodDeclarationSyntax { Body.Statements: { Count: > 1 } statements } || !ReturnsNothing(statements[^1]))
            {
                return null;
            }

            var branches = new Dictionary<SyntaxNode, string[]>();
            foreach (var statement in statements.Take(statements.Count - 1))
            {
                if (statement is not IfStatementSyntax { Else: null, Condition: BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression } condition } branch ||
                    (branch.Statement is BlockSyntax { Statements: [var only] } ? only : branch.Statement) is not ReturnStatementSyntax { Expression: not null } ||
                    (condition.Left, condition.Right) switch
                    {
                        (TypeOfExpressionSyntax typeOf, var other) => (typeOf, other),
                        (var other, TypeOfExpressionSyntax typeOf) => (typeOf, other),
                        _ => default
                    } is not ({ } dispatched, { } given) ||
                    model.GetSymbolInfo(given, token).Symbol is not IParameterSymbol { Type: var parameter } || !IsNamed(parameter, "System.Type") ||
                    model.GetSymbolInfo(condition, token).Symbol is not IMethodSymbol { Name: "op_Equality", ContainingType: var equality } || !IsNamed(equality, "System.Type") ||
                    model.GetTypeInfo(dispatched.Type, token).Type is not { } type || DispatchKeys(type) is not { Length: > 0 } keys)
                {
                    return null;
                }

                branches.Add(branch, keys);
            }

            return branches;

            // The types of the repository that it holds, or else the key of the type of libraries.
            string[]? DispatchKeys(ITypeSymbol type)
            {
                var own = OwnTypes(type).Select(TypeKey).Distinct(StringComparer.Ordinal).ToArray();
                return own.Length > 0 ? own : LibraryKey(type) is { } key && key != AnyLibraryType ? [key] : null;
            }

            IEnumerable<INamedTypeSymbol> OwnTypes(ITypeSymbol type) => type switch
            {
                IArrayTypeSymbol array => OwnTypes(array.ElementType),
                INamedTypeSymbol named when InSource(named) => [named],
                INamedTypeSymbol named => AllTypeArguments(named).SelectMany(OwnTypes),
                _ => []
            };
        }

        // return null; or return default;, which runs no code: unless a user-defined conversion turns the value into the return type.
        private bool ReturnsNothing(SyntaxNode statement) => statement is ReturnStatementSyntax { Expression: { } value } && IsNothing(value);

        private bool IsNothing(ExpressionSyntax value) =>
            value is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression } &&
            model.GetConversion(value, token).MethodSymbol == null;

        // A declaration whose only code returns null, such as an overload that leaves every type to another one, has no code of its own.
        private bool RunsNothing(SyntaxNode code) => code switch
        {
            BaseMethodDeclarationSyntax { Body.Statements: [var only] } => ReturnsNothing(only),
            BaseMethodDeclarationSyntax { ExpressionBody.Expression: var value } => IsNothing(value),
            _ => false
        };

        // List<string?> and List<string> are the same type to a library, and so are (int X, int Y) and (int, int), also inside
        // other types: write tuples as ValueTuple, without element names.
        private static readonly SymbolDisplayFormat LibraryFormat = SourceImpact.KeyFormat
            .RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier)
            .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

        // Types of libraries that code asks a library for. Code that asks for a type of the repository uses it already.
        private void AddAsks(Member member, IEnumerable<ITypeSymbol> types, bool open = true)
        {
            foreach (var type in types)
            {
                if (LibraryKey(type) is { } key && (open || key != AnyLibraryType))
                {
                    (member.Asks ??= new(StringComparer.Ordinal)).Add(key);
                }
            }
        }

        // The key of a closed type of libraries, such as List<Guid>, or null when it holds a type of the repository or a type parameter.
        // A type of libraries that holds a type parameter, such as List<T> in a generic helper, is AnyLibraryType: what it stands
        // for depends on the caller. A bare type parameter is asked for at the call site that closes it.
        private string? LibraryKey(ITypeSymbol type)
        {
            if (!_libraryKeys.TryGetValue(type, out var key))
            {
                _libraryKeys.Add(type, key = type is ITypeParameterSymbol || Library(type) is not { } open ? null
                    : open ? AnyLibraryType : WithoutDynamic(type).ToDisplayString(LibraryFormat));
            }

            return key;

            // Null when it holds a type of the repository, else whether it holds a type parameter.
            bool? Library(ITypeSymbol candidate) => candidate switch
            {
                ITypeParameterSymbol => true,
                IDynamicTypeSymbol => false,
                IArrayTypeSymbol array => Library(array.ElementType),
                INamedTypeSymbol named when !InSource(named) => AllTypeArguments(named).Select(Library).Aggregate((bool?)false,
                    (all, next) => all == null || next == null ? null : all.Value || next.Value),
                _ => null
            };
        }

        // dynamic is object to a library, also inside other types.
        private ITypeSymbol WithoutDynamic(ITypeSymbol type) => type switch
        {
            IDynamicTypeSymbol => model.Compilation.GetSpecialType(SpecialType.System_Object),
            IArrayTypeSymbol array => model.Compilation.CreateArrayTypeSymbol(WithoutDynamic(array.ElementType), array.Rank),
            INamedTypeSymbol { IsGenericType: true } named when AllTypeArguments(named).Any(argument => argument is IDynamicTypeSymbol or IArrayTypeSymbol or INamedTypeSymbol { IsGenericType: true }) =>
                Rebuilt(named.ContainingType is { } outer && AllTypeArguments(outer).Any()
                    ? ((INamedTypeSymbol)WithoutDynamic(outer)).GetTypeMembers(named.Name, named.Arity).First()
                    : named.ConstructedFrom, named),
            _ => type
        };

        // A type nested in a generic type, such as Dictionary<string, List<int>>.Enumerator, has no type arguments of its own.
        private ITypeSymbol Rebuilt(INamedTypeSymbol definition, INamedTypeSymbol named) =>
            named.Arity == 0 ? definition : definition.Construct([.. named.TypeArguments.Select(WithoutDynamic)]);

        private IEnumerable<string> LibraryTypes(InvocationExpressionSyntax call) =>
            model.GetSymbolInfo(call, token).Symbol is IMethodSymbol method
                ? method.TypeArguments.Concat(AllTypeArguments(method.ContainingType))
                    .Concat(call.ArgumentList.DescendantNodes().OfType<TypeOfExpressionSyntax>().Select(typeOf => model.GetTypeInfo(typeOf.Type, token).Type).OfType<ITypeSymbol>())
                    .Select(LibraryKey).OfType<string>().Where(key => key != AnyLibraryType)
                : [];

        // The compiler calls the builder that a task-like return type declares, with no call in the source.
        private void AddBuilder(Member member, IMethodSymbol? method)
        {
            if (method is { IsAsync: true, ReturnType: INamedTypeSymbol returned })
            {
                AddAttributes(member, returned.OriginalDefinition.GetAttributes()
                    .Where(attribute => IsNamed(attribute.AttributeClass, "System.Runtime.CompilerServices.AsyncMethodBuilderAttribute")), returned);
            }
        }

        private void AddHooks(IMethodSymbol method, string key, string owner)
        {
            foreach (var attribute in method.GetAttributes())
            {
                if (IsNamed(attribute.AttributeClass, "System.Runtime.CompilerServices.ModuleInitializerAttribute"))
                {
                    part.Startup.Add(key);
                }
                else if (IsNamed(attribute.AttributeClass, "System.Runtime.CompilerServices.UnsafeAccessorAttribute"))
                {
                    // The first parameter is the type it reaches into. A constructor accessor returns that type instead.
                    AddNames(part.Member(key).Names, method.Parameters.Take(1).Select(parameter => parameter.Type).Append(method.ReturnType));
                }
                else if (SourceImpact.Hook(attribute.AttributeClass))
                {
                    // Test and Class hooks run only for tests of the declaring class.
                    var scope = attribute.ConstructorArguments is [{ Kind: TypedConstantKind.Enum, Type: { } hook } value, ..]
                        ? hook.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(field => Equals(field.ConstantValue, value.Value))?.Name
                        : null;
                    if (attribute.AttributeClass!.Name is "BeforeAttribute" or "AfterAttribute" && scope is "Test" or "Class")
                    {
                        part.Member(owner + "::.initializers").Calls.Add(key);
                    }
                    else
                    {
                        part.Startup.Add(key);
                    }
                }
            }
        }

        private void AddAttributes(Member member, IEnumerable<AttributeData> attributes, INamedTypeSymbol? owner)
        {
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass is not { } type)
                {
                    continue;
                }

                AddNames(member.Names, [type]);
                AddNames(member.Attributes, [type]);
                foreach (var argument in attribute.ConstructorArguments.Concat(attribute.NamedArguments.Select(pair => pair.Value)))
                {
                    AddConstant(argument);
                }
            }

            void AddConstant(TypedConstant constant)
            {
                if (constant.Kind == TypedConstantKind.Array)
                {
                    foreach (var value in constant.IsNull ? [] : constant.Values)
                    {
                        AddConstant(value);
                    }
                }
                else if (constant.Kind == TypedConstantKind.Type && constant.Value is ITypeSymbol type)
                {
                    // Constructing the attribute can create the type it is given.
                    AddNames(member.Names, [type]);
                    AddNames(member.Attributes, [type]);
                }
                else if (constant.Value is string name)
                {
                    // Data sources and dependencies name members of the class or its bases.
                    for (var current = owner; current != null && InSource(current); current = current.BaseType)
                    {
                        foreach (var target in current.GetMembers(name))
                        {
                            member.Calls.Add(Key(target));
                        }
                    }
                }
            }
        }

        // A data source without an explicit type creates the type of the parameter or property.
        private static bool HasDataSource(ISymbol symbol) =>
            symbol.GetAttributes().Any(attribute => SourceImpact.DataSource(attribute.AttributeClass));

        // Outer<Item>.Nested has its argument on the containing type.
        private static IEnumerable<ITypeSymbol> AllTypeArguments(INamedTypeSymbol type) =>
            type.ContainingType is { IsGenericType: true } outer ? type.TypeArguments.Concat(AllTypeArguments(outer)) : type.TypeArguments;

        private void AddNames(HashSet<string> names, IEnumerable<ITypeSymbol> types, bool skipInterfaces = false)
        {
            foreach (var type in types)
            {
                if (type is IArrayTypeSymbol array)
                {
                    AddNames(names, [array.ElementType], skipInterfaces);
                }
                else if (type is IPointerTypeSymbol pointer)
                {
                    AddNames(names, [pointer.PointedAtType], skipInterfaces);
                }
                else if (type is IFunctionPointerTypeSymbol { Signature: var signature })
                {
                    AddNames(names, signature.Parameters.Select(parameter => parameter.Type).Append(signature.ReturnType), skipInterfaces);
                }
                else if (type is INamedTypeSymbol named)
                {
                    if (InSource(named) && (!skipInterfaces || named.TypeKind != TypeKind.Interface))
                    {
                        names.Add(TypeKey(named));
                    }

                    AddNames(names, AllTypeArguments(named), skipInterfaces);
                }
            }
        }

        /// <summary>
        /// The registrations of a module initializer, with the types that each one counts for. A registration for only types of
        /// libraries, such as the List&lt;Guid&gt; of a property that MessagePack 4 registers with RegisterHarvested, counts for those
        /// types, which code asks the library for (see Member.Asks), and for the types of the registrations that hand the library
        /// the same arguments, such as the generated factory. Without such a registration it is ordinary code: the library can ask
        /// for a type of its own where the code of the repository does not.
        /// </summary>
        private Dictionary<SyntaxNode, string[]> Registrations(SyntaxNode code)
        {
            var calls = code.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Select(call => (Call: call, Types: Registered(call))).Where(pair => pair.Types != null).ToArray();
            var registrations = calls.Where(pair => pair.Types!.Length > 0).ToDictionary(pair => (SyntaxNode)pair.Call, pair => pair.Types!);
            if (registrations.Count == calls.Length)
            {
                return registrations;
            }

            var byArguments = registrations.GroupBy(pair => Arguments((InvocationExpressionSyntax)pair.Key), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.SelectMany(pair => pair.Value).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
            foreach (var (call, _) in calls.Where(pair => pair.Types!.Length == 0))
            {
                if (byArguments.TryGetValue(Arguments(call), out var types))
                {
                    registrations.Add(call, [.. types, .. LibraryTypes(call)]);
                }
            }

            return registrations;

            static string Arguments(InvocationExpressionSyntax call) => string.Join(" ", call.ArgumentList.DescendantTokens().Select(token => token.Text));
        }

        /// <param name="initializer">The key of the member when it is a module initializer, whose registrations count only for their types.</param>
        /// <param name="dispatcher">The key of another member, whose branches count only for their types when it dispatches on a type.</param>
        private void AddCode(Member member, SyntaxNode code, string? initializer = null, string? dispatcher = null)
        {
            _eager = initializer == null ? null : new(StringComparer.Ordinal);
            var registrations = initializer == null ? null : Registrations(code);
            if (_eager is { Count: > 0 } && registrations is { Count: > 0 })
            {
                (member.Eager ??= new(StringComparer.Ordinal)).UnionWith(_eager);
            }

            _eager = null;
            var onlyRegisters = false;
            if (registrations is { Count: > 0 } && code is BaseMethodDeclarationSyntax method)
            {
                IEnumerable<ExpressionSyntax?> statements = method.ExpressionBody is { } arrow
                    ? [arrow.Expression]
                    : method.Body?.Statements.Select(statement => (statement as ExpressionStatementSyntax)?.Expression) ?? [];
                onlyRegisters = statements.All(expression => expression != null && registrations.ContainsKey(expression));
            }
            else if (dispatcher != null && Dispatches(code) is { } branches)
            {
                registrations = branches;
                initializer = dispatcher;
                onlyRegisters = true;
            }

            if (onlyRegisters)
            {
                member.OnlyRegisters = true;
            }
            else if (dispatcher == null || !RunsNothing(code))
            {
                member.Ordinary = true;
            }
            foreach (var node in code.DescendantNodes(node => node is not AttributeListSyntax && registrations?.ContainsKey(node) != true))
            {
                if (registrations != null && registrations.TryGetValue(node, out var types))
                {
                    AddRegistration(member, initializer!, node, types);
                    continue;
                }

                if (node is LocalFunctionStatementSyntax local)
                {
                    if (model.GetDeclaredSymbol(local, token) is IMethodSymbol localMethod)
                    {
                        AddBuilder(member, localMethod);
                        AddAttributes(member, localMethod.GetAttributes()
                            .Concat(localMethod.GetReturnTypeAttributes())
                            .Concat(localMethod.TypeParameters.SelectMany(parameter => parameter.GetAttributes()))
                            .Concat(localMethod.Parameters.SelectMany(parameter => parameter.GetAttributes())), localMethod.ContainingType);
                    }

                    foreach (var attributes in local.AttributeLists
                                 .Concat(local.ParameterList.Parameters.SelectMany(parameter => parameter.AttributeLists))
                                 .Concat(local.TypeParameterList?.Parameters.SelectMany(parameter => parameter.AttributeLists) ?? []))
                    {
                        AddUses(member.Uses, attributes);
                    }
                }
                else if (node is AnonymousFunctionExpressionSyntax)
                {
                    AddBuilder(member, model.GetSymbolInfo(node, token).Symbol as IMethodSymbol);
                }

                switch (node)
                {
                    case GenericNameSyntax generic:
                        var arguments = generic.TypeArgumentList.Arguments.Select(argument => model.GetTypeInfo(argument, token).Type).OfType<ITypeSymbol>().ToArray();
                        AddNames(member.Names, arguments);
                        // Such as a method group, Registry.Resolve<string>, which the switch does not hand to AddExpression.
                        AddAsks(member, arguments);
                        break;
                    case TypeOfExpressionSyntax typeOf when model.GetTypeInfo(typeOf.Type, token).Type is { } type:
                        // typeof(T).Assembly passed to new ResourceManager(...) only identifies the embedding assembly,
                        // not T's members (e.g. strongly-typed *.Designer.cs and ResourceManager fields) (#8193).
                        if (!IsResourceManagerAssemblyArg(typeOf))
                        {
                            AddNames(member.Names, [type]);
                            AddAsks(member, [type]);
                        }
                        break;
                    case CommonForEachStatementSyntax loop:
                        var loopInfo = model.GetForEachStatementInfo(loop);
                        AddSymbol(member, loopInfo.GetEnumeratorMethod);
                        AddSymbol(member, loopInfo.MoveNextMethod);
                        AddSymbol(member, loopInfo.CurrentProperty);
                        AddSymbol(member, loopInfo.DisposeMethod);
                        AddSymbol(member, loopInfo.CurrentConversion.MethodSymbol);
                        AddSymbol(member, loopInfo.ElementConversion.MethodSymbol);
                        AddUses(member.Uses, loopInfo.ElementType);
                        member.UsesFound |= loop is ForEachStatementSyntax each && CarriesFound(loopInfo.ElementType) &&
                            !CarriesFound(model.GetDeclaredSymbol(each, token)?.Type);
                        if (loop is ForEachVariableStatementSyntax variables)
                        {
                            AddDeconstruction(member, model.GetDeconstructionInfo(variables));
                        }

                        break;
                    case UsingStatementSyntax { Expression: { } resource }:
                        AddDisposal(member, model.GetTypeInfo(resource, token).Type);
                        break;
                    case VariableDeclarationSyntax { Parent: UsingStatementSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } } resource:
                        AddDisposal(member, model.GetTypeInfo(resource.Type, token).Type);
                        break;
                    case ListPatternSyntax when model.GetOperation(node, token) is IListPatternOperation list:
                        AddSymbol(member, list.LengthSymbol);
                        AddSymbol(member, list.IndexerSymbol);
                        break;
                    case DeclarationPatternSyntax or VarPatternSyntax or RecursivePatternSyntax when model.GetOperation(node, token) is IPatternOperation pattern:
                        member.UsesFound |= CarriesFound(pattern.InputType) && !CarriesFound(pattern.NarrowedType);
                        break;
                    case SlicePatternSyntax when model.GetOperation(node, token) is ISlicePatternOperation slice:
                        AddSymbol(member, slice.SliceSymbol);
                        break;
                    case SpreadElementSyntax spread when model.GetTypeInfo(spread.Expression, token).Type is { } spreadType:
                        // A spread can read the size, and enumerates the source without a loop.
                        foreach (var name in (string[])["Length", "Count", "GetEnumerator"])
                        {
                            foreach (var candidate in model.LookupSymbols(spread.SpanStart, spreadType, name, includeReducedExtensionMethods: true))
                            {
                                AddSymbol(member, candidate);
                            }
                        }

                        AddSymbol(member, (model.GetOperation(spread, token) as ISpreadOperation)?.ElementConversion.MethodSymbol);
                        break;
                    case QueryClauseSyntax clause:
                        var query = model.GetQueryClauseInfo(clause, token);
                        AddSymbol(member, query.CastInfo.Symbol);
                        AddSymbol(member, query.OperationInfo.Symbol);
                        break;
                    case SelectOrGroupClauseSyntax or OrderingSyntax:
                        AddSymbol(member, model.GetSymbolInfo(node, token).Symbol);
                        break;
                    // Binds to the same symbol as its operand, which follows.
                    case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }:
                        break;
                    case ExpressionSyntax expression:
                        AddExpression(member, expression);
                        break;
                }
            }
        }

        private void AddExpression(Member member, ExpressionSyntax expression)
        {
            var conversion = model.GetConversion(expression, token);
            AddSymbol(member, conversion.MethodSymbol);
            // Code that receives a plain object can only use it through reflection, as serializers do.
            var info = model.GetTypeInfo(expression, token);
            AddUses(member.Uses, info.Type);
            AddUses(member.Uses, info.ConvertedType);
            AddStruct(member, info.Type);
            // A member that reflection found, handed on anywhere, as an argument, an element or a stored value, can be run
            // there. So can one cast to another type, which can be cast back wherever it goes.
            if ((CarriesMember(info.Type) || expression is CastExpressionSyntax cast && CarriesMember(model.GetTypeInfo(cast.Expression, token).Type) ||
                    expression is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } hiding && CarriesMember(model.GetTypeInfo(hiding.Left, token).Type)) &&
                Escapes(expression))
            {
                member.InvokesMembers = true;
            }

            AddFoundUse(member, expression, info);
            // A value whose type is only known at run time leaves with the type it has here, as a plain object does.
            if (info is { ConvertedType.TypeKind: TypeKind.Dynamic, Type: { TypeKind: not TypeKind.Dynamic } known })
            {
                AddNames(member.Names, [known]);
                AddAsks(member, [Unwrapped(known)]);
            }
            else if (expression is CastExpressionSyntax casted && info.Type?.TypeKind == TypeKind.Dynamic &&
                model.GetTypeInfo(casted.Expression, token).Type is { TypeKind: not TypeKind.Dynamic } bound)
            {
                AddNames(member.Names, [bound]);
                AddAsks(member, [Unwrapped(bound)]);
            }

            if (conversion.IsReference && info.ConvertedType is { } target && info.Type is { } hidden)
            {
                if (target.SpecialType == SpecialType.System_Object)
                {
                    AddNames(member.Names, [hidden]);
                    // Code that gets the value, such as a serializer, can ask a library for its type, which a dispatch on the type answers.
                    AddAsks(member, [hidden]);
                }

                // An interface such as ICustomAttributeProvider hides the assembly as well as object does.
                if (HoldsAssembly(hidden) && !HoldsAssembly(target) && !InSource(target) &&
                    // A loop over an array converts it to enumerate it. What counts is the variable.
                    !(expression.Parent is ForEachStatementSyntax loop && loop.Expression == expression && HoldsAssembly(model.GetDeclaredSymbol(loop, token)!.Type)))
                {
                    member.Unknown ??= "an assembly passed as " + target.ToDisplayString();
                }
            }

            if (conversion.IsInterpolatedStringHandler || conversion.IsCollectionExpression || conversion.IsBoxing)
            {
                // The compiler creates the target, or an instance of a value type that interfaces can call.
                AddNames(member.Names, new[] { conversion.IsBoxing ? info.Type : info.ConvertedType }.OfType<ITypeSymbol>());
                if (conversion.IsBoxing && info.Type is { } boxed)
                {
                    // Code that gets the boxed value, such as a serializer, can ask a library for its type, as for a reference above.
                    AddAsks(member, [Unwrapped(boxed)]);
                }
            }

            // (object)value and value as object hand on the value as an implicit conversion does.
            if ((expression is CastExpressionSyntax || expression is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression }) &&
                model.GetOperation(expression, token) is IConversionOperation { Operand.Type: { } operand, Type: { } converted } explicitly &&
                (explicitly.GetConversion().IsBoxing || explicitly.GetConversion().IsReference && converted.SpecialType == SpecialType.System_Object))
            {
                AddNames(member.Names, [operand]);
                AddAsks(member, [Unwrapped(operand)]);
            }

            if (expression is AwaitExpressionSyntax awaited)
            {
                var awaiter = model.GetAwaitExpressionInfo(awaited);
                AddSymbol(member, awaiter.GetAwaiterMethod);
                AddSymbol(member, awaiter.GetResultMethod);
                AddSymbol(member, awaiter.IsCompletedProperty);
            }

            if (expression is AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } assignment)
            {
                AddDeconstruction(member, model.GetDeconstructionInfo(assignment));
            }

            // Comparing tuples calls the operators of their elements. No symbol names those operators.
            if (expression is BinaryExpressionSyntax && model.GetOperation(expression, token) is ITupleBinaryOperation tuples)
            {
                AddNames(member.Names, new[] { tuples.LeftOperand.Type, tuples.RightOperand.Type }.OfType<ITypeSymbol>());
            }

            // Index and Range can become a size read and an integer indexer or Slice call.
            if (expression is ElementAccessExpressionSyntax or ElementBindingExpressionSyntax &&
                model.GetOperation(expression, token) is IImplicitIndexerReferenceOperation access)
            {
                AddSymbol(member, access.LengthSymbol);
                AddSymbol(member, access.IndexerSymbol);
                return;
            }

            if (expression is CollectionExpressionSyntax && model.GetOperation(expression, token) is ICollectionExpressionOperation collection)
            {
                AddSymbol(member, collection.ConstructMethod);
            }

            if (expression.Parent is InitializerExpressionSyntax initializer && initializer.IsKind(SyntaxKind.CollectionInitializerExpression))
            {
                AddSymbol(member, model.GetCollectionInitializerSymbolInfo(expression, token).Symbol);
            }

            if (expression is WithExpressionSyntax copy && model.GetTypeInfo(copy.Expression, token).Type is INamedTypeSymbol copied && InSource(copied))
            {
                member.Creates.Add(TypeKey(copied));
            }

            if (expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or SimpleNameSyntax or ElementAccessExpressionSyntax or
                ElementBindingExpressionSyntax or BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax)
            {
                var symbol = model.GetSymbolInfo(expression, token);
                // Reading a constant or an enum member calls nothing.
                AddUses(member.Uses, symbol.Symbol?.ContainingType);
                AddFallback(member, expression, symbol.Symbol);
                if (NamesKnownType(member, expression, symbol.Symbol))
                {
                    return;
                }

                if (symbol.CandidateReason == CandidateReason.LateBound && AddLateBound(member, expression))
                {
                    return;
                }

                if (expression is InvocationExpressionSyntax call && symbol.Symbol is IMethodSymbol { Name: "GetType", ContainingType.SpecialType: SpecialType.System_Object } &&
                    !OnlyIdentifiesType(expression, model, token))
                {
                    member.FindsMembers = true;
                    // The type it hands on can be asked for, such as by a method that dispatches on it: the type of the receiver when that
                    // is exact, else any type of libraries. A type that derives from one of the repository is of the repository too.
                    // value?.GetType() binds to the receiver of the conditional access. GetType() alone is of this type, of the repository.
                    var owner = call.Expression switch
                    {
                        MemberAccessExpressionSyntax typed => typed.Expression,
                        MemberBindingExpressionSyntax => call.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                            .FirstOrDefault(access => access.WhenNotNull.Span.Contains(call.Span))?.Expression,
                        _ => null
                    };
                    if (owner == null && call.Expression is not SimpleNameSyntax)
                    {
                        (member.Asks ??= new(StringComparer.Ordinal)).Add(AnyLibraryType);
                    }
                    else if (owner != null && Unwrapped(model.GetTypeInfo(owner, token).Type) is { } instance && LibraryKey(instance) != null)
                    {
                        if (Exact(instance))
                        {
                            AddAsks(member, [instance]);
                        }
                        else
                        {
                            (member.Asks ??= new(StringComparer.Ordinal)).Add(AnyLibraryType);
                        }
                    }
                }
                else if (symbol.Symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol && !InSource(symbol.Symbol) && HandsOnTypes(symbol.Symbol) &&
                    symbol.Symbol is not IMethodSymbol { Name: "GetType", ContainingType.SpecialType: SpecialType.System_Object } &&
                    !OnlyIdentifiesType(Whole(expression), model, token))
                {
                    // A type that a library works out, such as GetElementType, BaseType or MakeGenericType, or Type.GetType with a name
                    // that is not a constant, can be any type of libraries.
                    (member.Asks ??= new(StringComparer.Ordinal)).Add(AnyLibraryType);
                }

                if (symbol.Symbol != null && InvokesMembers(symbol.Symbol))
                {
                    member.InvokesMembers = true;
                }

                if (symbol.Symbol != null && FindsMembers(symbol.Symbol))
                {
                    // typeof names the type, and that already follows every member.
                    member.FindsMembers |= TypeOfReceiver(expression) == null;
                    return;
                }

                if (symbol.Symbol != null && FindsFields(symbol.Symbol))
                {
                    member.FindsFields |= TypeOfReceiver(expression) == null;
                    return;
                }

                if (symbol.Symbol is { Name: "GetNestedType" or "GetNestedTypes" } && IsNamed(symbol.Symbol.ContainingType, "System.Type") &&
                    TypeOfReceiver(expression) is { } receiver && model.GetTypeInfo(receiver.Type, token).Type is INamedTypeSymbol outer && InSource(outer))
                {
                    AddNames(member.Names, outer.GetTypeMembers());
                    return;
                }

                if (symbol.Symbol != null)
                {
                    RecordResourceRead(member, expression, symbol.Symbol);
                }

                AddSymbol(member, symbol.Symbol, expression);
                if (symbol.CandidateReason == CandidateReason.LateBound || symbol.Symbol == null &&
                    model.GetTypeInfo(expression, token).Type?.TypeKind == TypeKind.Dynamic && expression is not SimpleNameSyntax)
                {
                    member.Unknown ??= "dynamic";
                }
            }
        }

        // The slot of the conversions that types declare. The binder looks for them on the types of the values at run time.
        private const string Conversions = "<run time>::conversion";

        /// <summary>
        /// Follows a call where only arguments are dynamic: the type it looks in and the name are known, so it runs an overload of that
        /// name (#8323). False when it can run something else, or when its result goes on as a dynamic value.
        /// </summary>
        private bool AddLateBound(Member member, ExpressionSyntax expression)
        {
            var call = expression as InvocationExpressionSyntax ?? Whole(expression) as InvocationExpressionSyntax ??
                expression.Ancestors().OfType<InvocationExpressionSyntax>().FirstOrDefault(candidate => candidate.Expression == expression);
            if (call == null || model.GetOperation(call, token) is not IDynamicInvocationOperation { Operation: IDynamicMemberReferenceOperation reference } ||
                reference.Instance is { Type: null or { TypeKind: TypeKind.Dynamic } })
            {
                return false;
            }

            // The binder at run time can also pick an overload that the compiler ruled out here.
            var bound = model.GetSymbolInfo(call, token);
            var candidates = bound.CandidateSymbols.Append(bound.Symbol).OfType<IMethodSymbol>().ToArray();
            var receiver = reference.Instance?.Type ?? reference.ContainingType ?? candidates.FirstOrDefault()?.ContainingType;
            if (candidates.Length == 0 || receiver is not INamedTypeSymbol named)
            {
                return false;
            }

            for (var container = named; container != null; container = reference.Instance == null ? container.ContainingType : null)
            {
                candidates = [.. candidates, .. Bases(container).Concat(container.AllInterfaces).SelectMany(type => type.GetMembers(reference.MemberName)).OfType<IMethodSymbol>()];
            }

            // A generic method learns its type argument from the value, and a library can read any member of the value.
            if (candidates.Any(candidate => !InSource(candidate) || candidate.IsGenericMethod) || !EndsHere(call, candidates))
            {
                return false;
            }

            foreach (var candidate in candidates.Distinct<IMethodSymbol>(SymbolEqualityComparer.Default))
            {
                AddSymbol(member, candidate);
                foreach (var parameter in candidate.Parameters)
                {
                    AddConversions(member, parameter.Type);
                    // Each argument for a params array converts to the element type. C# allows no other params with dynamic arguments.
                    if (parameter is { IsParams: true, Type: IArrayTypeSymbol array })
                    {
                        AddConversions(member, array.ElementType);
                    }
                }
            }

            member.Dispatches.Add(Conversions);
            return true;

            // Whether the result is dropped or gets a static type at once. Awaiting a task gives another dynamic result.
            bool EndsHere(ExpressionSyntax value, IMethodSymbol[] methods)
            {
                while (value.Parent is ParenthesizedExpressionSyntax or AwaitExpressionSyntax)
                {
                    if (value.Parent is AwaitExpressionSyntax && !methods.All(method =>
                            IsNamed(method.ReturnType, "System.Threading.Tasks.Task") || IsNamed(method.ReturnType, "System.Threading.Tasks.ValueTask")))
                    {
                        return false;
                    }

                    value = (ExpressionSyntax)value.Parent;
                }

                if (value.Parent is ExpressionStatementSyntax ||
                    value.Parent is ArrowExpressionClauseSyntax { Parent: BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax } arrow &&
                    model.GetDeclaredSymbol(arrow.Parent!, token) is IMethodSymbol owner &&
                    // The body of an async method that returns a task without a result drops it too.
                    (owner.ReturnsVoid || owner.IsAsync && owner.ReturnType is INamedTypeSymbol { IsGenericType: false }))
                {
                    return true;
                }

                var target = value.Parent is CastExpressionSyntax cast ? model.GetTypeInfo(cast, token).Type : model.GetTypeInfo(value, token).ConvertedType;
                if (target is null or { TypeKind: TypeKind.Dynamic } or { SpecialType: SpecialType.System_Object })
                {
                    return false;
                }

                AddConversions(member, target);
                return true;
            }
        }

        // The conversions that the target of a run-time conversion declares.
        private void AddConversions(Member member, ITypeSymbol target)
        {
            foreach (var conversion in (Unwrapped(target) as INamedTypeSymbol is { } named ? Bases(named) : [])
                         .SelectMany(type => type.GetMembers(WellKnownMemberNames.ImplicitConversionName).Concat(type.GetMembers(WellKnownMemberNames.ExplicitConversionName))))
            {
                AddSymbol(member, conversion);
            }
        }

        // A call can only bind to a method of another type where the types that it looks in first have none that fits (#8324).
        private void AddFallback(Member member, ExpressionSyntax expression, ISymbol? symbol)
        {
            // A property or field that holds a delegate is called in the same way.
            if (expression is not SimpleNameSyntax name || symbol is not (IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.ReducedExtension } or
                    IPropertySymbol { Type.TypeKind: TypeKind.Delegate or TypeKind.Dynamic } or IFieldSymbol { Type.TypeKind: TypeKind.Delegate or TypeKind.Dynamic }))
            {
                return;
            }

            ITypeSymbol? first;
            // Every type that the call looks in, which it does in order.
            INamedTypeSymbol[] scopes;
            if (name.Parent is MemberAccessExpressionSyntax access && access.Name == name)
            {
                first = model.GetTypeInfo(access.Expression, token).Type;
                // The edit declares its methods in this repository, so a type of a library had none.
                if (first is not (null or ITypeParameterSymbol) && !InSource(first))
                {
                    return;
                }

                scopes = first is INamedTypeSymbol receiver ? [receiver] : [];
            }
            else
            {
                first = name.Parent is MemberBindingExpressionSyntax || name.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } declaration
                    ? null
                    : model.GetDeclaredSymbol(declaration, token);
                scopes = first is INamedTypeSymbol inner ? [.. Containers(inner)] : [];
            }

            var declaring = ((symbol as IMethodSymbol)?.ReducedFrom ?? symbol).ContainingType?.OriginalDefinition;
            if (SymbolEqualityComparer.Default.Equals(first?.OriginalDefinition, declaring))
            {
                return;
            }

            // An extension class or a using static directive can come from anywhere. One that has the method now can have hidden another before.
            var inherits = symbol is not IMethodSymbol { MethodKind: MethodKind.ReducedExtension } && scopes.Any(scope => Bases(scope).Concat(scope.AllInterfaces)
                .Any(type => SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, declaring)));
            member.AddFallback(symbol.Name, inherits ? scopes.Select(TypeKey) : [AnyType]);

            static IEnumerable<INamedTypeSymbol> Containers(INamedTypeSymbol type)
            {
                for (var current = type; current != null; current = current.ContainingType)
                {
                    yield return current;
                }
            }
        }

        // What follows tells apart code that only looks at types that a search found from code that can create or run them (#8322).
        private readonly Dictionary<ITypeSymbol, bool> _carriesFound = new(SymbolEqualityComparer.Default);

        // A type, a member, an assembly, or something that holds one, also through the types of its members.
        private bool CarriesFound(ITypeSymbol? type)
        {
            if (type == null)
            {
                return false;
            }

            if (_carriesFound.TryGetValue(type, out var known))
            {
                return known;
            }

            // Types can refer to each other, so only a finished search tells that none of them holds one.
            var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) { type };
            var pending = new Stack<ITypeSymbol>([type]);
            while (pending.TryPop(out var current))
            {
                if (_carriesFound.TryGetValue(current, out known) ? known : current is INamedTypeSymbol found && (CarriesMember(found) || HoldsAssembly(found) ||
                        IsNamed(found, "System.Reflection.ParameterInfo") || IsNamed(found, "System.RuntimeTypeHandle") || IsNamed(found, "System.RuntimeFieldHandle")))
                {
                    return _carriesFound[type] = true;
                }

                foreach (var next in Held(current))
                {
                    if (seen.Add(next))
                    {
                        pending.Push(next);
                    }
                }
            }

            foreach (var none in seen)
            {
                _carriesFound[none] = false;
            }

            return false;
        }

        // The types of what a value of the type can hold. The members count as declared, next to the type arguments that they can have:
        // those of a Node<T> with a Node<List<T>> would never end.
        private IEnumerable<ITypeSymbol> Held(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => [array.ElementType],
            INamedTypeSymbol named => AllTypeArguments(named)
                .Concat(named.IsTupleType ? named.TupleElements.Select(element => element.Type) : [])
                .Concat((named.IsAnonymousType || InSource(named)) && named.TypeKind != TypeKind.Enum
                    ? named.OriginalDefinition.GetMembers().Where(member => !member.IsStatic).SelectMany(member => member switch
                    {
                        IPropertySymbol property => [property.Type],
                        IFieldSymbol field => [field.Type],
                        // The type can keep a parameter of its primary constructor without a member that shows it.
                        IMethodSymbol { MethodKind: MethodKind.Constructor } constructor when
                            constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(token) is TypeDeclarationSyntax) =>
                            constructor.Parameters.Select(parameter => parameter.Type),
                        _ => Enumerable.Empty<ITypeSymbol>()
                    }).Concat(named.OriginalDefinition.BaseType is { } root ? [root] : [])
                    : []),
            _ => []
        };

        private void AddFoundUse(Member member, ExpressionSyntax expression, TypeInfo info)
        {
            // A cast or a conversion that hides the type, such as to object, hides what later code does with it.
            var hides = CarriesFound(info.Type) && info.ConvertedType is { } converted && !CarriesFound(converted) ||
                (expression is CastExpressionSyntax cast && CarriesFound(model.GetTypeInfo(cast.Expression, token).Type) ||
                    expression is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } binary && CarriesFound(model.GetTypeInfo(binary.Left, token).Type)) &&
                !CarriesFound(info.Type);
            // A loop over an array converts it to enumerate it. What counts is the variable, which AddCode looks at.
            if (hides && !IsRead(expression) && !(expression.Parent is CommonForEachStatementSyntax loop && loop.Expression == expression))
            {
                member.UsesFound = true;
            }

            // The name of a called method is part of the call.
            var whole = expression.Parent is MemberAccessExpressionSyntax qualified && qualified.Name == expression || expression.Parent is MemberBindingExpressionSyntax
                ? expression.Parent
                : expression;
            if (expression is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or SimpleNameSyntax or ElementAccessExpressionSyntax or
                    ElementBindingExpressionSyntax or BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax) ||
                expression is SimpleNameSyntax && whole.Parent is InvocationExpressionSyntax called && called.Expression == whole ||
                model.GetSymbolInfo(expression, token).Symbol is not { ContainingType: { } owner } symbol ||
                symbol is not (IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol) ||
                // The left side of an assignment is an expression of its own, and so are its operands. Only an operator runs code here.
                expression is (BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax) && !RunsOperator(expression))
            {
                return;
            }

            if (IsReflection(owner) && symbol.Name.StartsWith("GetCustomAttribute", StringComparison.Ordinal) && symbol.Name != "GetCustomAttributesData")
            {
                member.ReadsAttributes = true;
                return;
            }

            // .NET can hand what it sorts or selects to this, and nothing follows its code.
            member.UsesFound |= ReceivesFound(symbol);

            // The code of the repository is followed, unless a type parameter hides what it gets.
            if (InSource(symbol))
            {
                member.UsesFound |= symbol is IMethodSymbol generic && generic.TypeArguments.Any(CarriesFound) || AllTypeArguments(owner).Any(CarriesFound);
                return;
            }

            var receiver = (expression as InvocationExpressionSyntax)?.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Expression,
                MemberBindingExpressionSyntax binding => binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression,
                _ => null
            };
            var arguments = expression switch
            {
                BinaryExpressionSyntax binaryOperator => [binaryOperator.Left, binaryOperator.Right],
                AssignmentExpressionSyntax assignment => [assignment.Left, assignment.Right],
                PrefixUnaryExpressionSyntax prefix => [prefix.Operand],
                PostfixUnaryExpressionSyntax postfix => [postfix.Operand],
                _ => ArgumentsOf(expression)
            };
            if (OnlyReads(symbol, owner))
            {
                // What takes a value out of a collection as an object, such as Array.GetValue, hides what later code does with it.
                member.UsesFound |= !IsReflection(owner) && owner.TypeKind != TypeKind.Delegate &&
                    arguments.Append(receiver ?? (whole as MemberAccessExpressionSyntax)?.Expression).Any(Carries) &&
                    (HidesType(symbol switch { IMethodSymbol method => method.ReturnType, IPropertySymbol property => property.Type, _ => null }) ||
                        arguments.Any(argument => model.GetTypeInfo(argument, token).Type is IArrayTypeSymbol array && HidesType(array)));
                return;
            }

            // typeof names its type, and that follows every member already.
            member.UsesFound |= IsReflection(owner) && !IsNamed(owner, "System.Attribute") || arguments.Append(receiver).Any(Carries) ||
                expression is SimpleNameSyntax && (symbol is IMethodSymbol { Parameters: var parameters }
                    ? parameters.Any(parameter => CarriesFound(parameter.Type))
                    : CarriesFound(symbol switch { IPropertySymbol property => property.Type, IFieldSymbol field => field.Type, _ => null }));

            // A comparer or a delegate for found types that comes from a library.
            bool ReceivesFound(ISymbol source)
            {
                var type = source switch
                {
                    IMethodSymbol { MethodKind: MethodKind.Constructor } => owner,
                    IMethodSymbol method => method.ReturnType,
                    IPropertySymbol property => property.Type,
                    IFieldSymbol field => field.Type,
                    _ => null
                } as INamedTypeSymbol;
                if (type == null || !IsOutside(owner) && !(source is IMethodSymbol { MethodKind: MethodKind.Constructor } && Bases(owner).Any(IsOutside)))
                {
                    return false;
                }

                return type.TypeKind == TypeKind.Delegate && type.TypeArguments.Any(argument => CarriesFound(argument) || HidesType(argument)) ||
                    type.AllInterfaces.Append(type).Any(contract => contract.Name is "IComparer" or "IEqualityComparer" && InFramework(contract) &&
                        (!contract.IsGenericType || contract.TypeArguments.Any(argument => CarriesFound(argument) || HidesType(argument))));
            }

            bool IsOutside(INamedTypeSymbol type) => !InSource(type) && !InFramework(type);

            bool Carries(ExpressionSyntax? value) => value is not (null or TypeOfExpressionSyntax) &&
                CarriesFound(model.GetTypeInfo(value, token).Type ?? model.GetTypeInfo(value, token).ConvertedType);

            static bool HidesType(ITypeSymbol? type) => type switch
            {
                IArrayTypeSymbol array => HidesType(array.ElementType),
                INamedTypeSymbol named => named.SpecialType == SpecialType.System_Object || named.ContainingNamespace?.ToDisplayString() == "System.Collections" ||
                    named.TypeArguments.Any(HidesType),
                IDynamicTypeSymbol => true,
                _ => false
            };

            static IEnumerable<ExpressionSyntax> ArgumentsOf(ExpressionSyntax call) => (call switch
            {
                InvocationExpressionSyntax invocation => invocation.ArgumentList,
                BaseObjectCreationExpressionSyntax creation => creation.ArgumentList,
                ElementAccessExpressionSyntax element => element.ArgumentList,
                ElementBindingExpressionSyntax element => element.ArgumentList,
                _ => (BaseArgumentListSyntax?)null
            })?.Arguments.Select(argument => argument.Expression) ?? [];
        }

        // Whether an operator is a method outside .NET, which can do anything with its operands. Those of .NET, as of Type, only compare them.
        private bool RunsOperator(ExpressionSyntax expression) =>
            model.GetSymbolInfo(expression, token).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } method && !InFramework(method);

        // Whether a value that loses its type goes to code that only compares it or writes its name.
        private bool IsRead(ExpressionSyntax expression) => expression.Parent switch
        {
            ArgumentSyntax { Parent.Parent: ExpressionSyntax call } => model.GetSymbolInfo(call, token).Symbol is { ContainingType: { } owner } callee && !InSource(callee) &&
                OnlyReads(callee, owner) && (owner.SpecialType is SpecialType.System_String or SpecialType.System_Object || IsNamed(owner, "System.Type")),
            BinaryExpressionSyntax binary => (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression) ||
                binary.IsKind(SyntaxKind.AddExpression)) && !RunsOperator(binary),
            InterpolationSyntax { Parent: InterpolatedStringExpressionSyntax text } => model.GetTypeInfo(text, token).ConvertedType?.SpecialType == SpecialType.System_String,
            _ => false
        };

        private static bool IsReflection(INamedTypeSymbol type) => IsNamed(type, "System.Type") || IsNamed(type, "System.Attribute") ||
            type.ContainingNamespace?.ToDisplayString() == "System.Reflection";

        // Members outside the repository that only describe, compare or collect what they get, or hand it to code that is followed.
        // GetReferencedAssemblies is not one: an edited body can be the first to use an assembly, which adds a reference.
        private static bool OnlyReads(ISymbol symbol, INamedTypeSymbol owner)
        {
            var name = symbol.Name;
            var space = owner.ContainingNamespace?.ToDisplayString() ?? "";
            return owner.OriginalDefinition.ToDisplayString().Split('<')[0] switch
            {
                "System.Type" or "System.Reflection.TypeInfo" or "System.Reflection.MemberInfo" or "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" or
                    "System.Reflection.ConstructorInfo" or "System.Reflection.PropertyInfo" or "System.Reflection.FieldInfo" or "System.Reflection.EventInfo" or
                    "System.Reflection.ParameterInfo" => name is not ("Invoke" or "InvokeMember" or "GetValue" or "SetValue" or "GetValueDirect" or "SetValueDirect" or
                    "GetConstantValue" or "GetMethodBody" or "CreateDelegate" or "AddEventHandler" or "RemoveEventHandler" or "GetTypeFromProgID" or "GetTypeFromCLSID"),
                "System.Reflection.Assembly" => name is "GetType" or "GetTypes" or "GetExportedTypes" or "GetForwardedTypes" or "DefinedTypes" or "ExportedTypes" or
                    "GetName" or "FullName" or "ToString" or "Equals" or "GetHashCode" or "GetExecutingAssembly" or "GetEntryAssembly" or
                    "GetCallingAssembly" or "GetAssembly" or "Load" or "GetModules" or "Modules" or "ManifestModule" or "IsDefined" or "CustomAttributes" or
                    "GetCustomAttributesData" or "IsDynamic",
                "System.Reflection.Module" => name is "GetType" or "GetTypes" or "FindTypes" or "Name" or "Assembly",
                "System.Reflection.AssemblyName" or "System.Reflection.CustomAttributeData" or "System.Reflection.CustomAttributeTypedArgument" or
                    "System.Reflection.CustomAttributeNamedArgument" or "System.Reflection.RuntimeReflectionExtensions" or "System.Reflection.IntrospectionExtensions" or
                    "System.Reflection.CustomAttributeExtensions" or "System.Attribute" or "System.AppDomain" or
                    "System.Linq.Enumerable" or "System.Array" or "System.String" or "System.Object" or "System.Nullable" or "System.ValueTuple" or "System.Tuple" or
                    "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask" => name != "CreateInstance",
                _ => owner.TypeKind == TypeKind.Delegate && space == "System" || space.StartsWith("System.Collections", StringComparison.Ordinal) ||
                    space == "System.Linq" && owner.TypeKind == TypeKind.Interface ||
                    space == "TUnit.Assertions" || space.StartsWith("TUnit.Assertions.", StringComparison.Ordinal)
            };
        }

        private static bool InNameOf(ExpressionSyntax expression) =>
            expression.Ancestors().TakeWhile(node => node is not StatementSyntax and not MemberDeclarationSyntax)
                .Any(node => node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } });

        private bool IsResourceManagerAssemblyArg(TypeOfExpressionSyntax typeOf) =>
            typeOf.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly", Parent: ArgumentSyntax { Parent.Parent: BaseObjectCreationExpressionSyntax creation } } &&
            IsNamed(model.GetTypeInfo(creation, token).Type, "System.Resources.ResourceManager");

        // Tracks reads of embedded .resx resources through ResourceManager, IStringLocalizer, or Assembly manifest streams (#8193).
        private void RecordResourceRead(Member member, ExpressionSyntax expression, ISymbol symbol)
        {
            if (expression is SimpleNameSyntax groupName && symbol is IMethodSymbol groupMethod && groupMethod.ContainingType is { } groupOwner &&
                (groupName.Parent is MemberAccessExpressionSyntax groupAccess && groupAccess.Name == groupName ? groupAccess :
                    groupName.Parent is MemberBindingExpressionSyntax groupBinding && groupBinding.Name == groupName ? groupBinding : (ExpressionSyntax)groupName) is var whole &&
                !(whole.Parent is InvocationExpressionSyntax invoked && invoked.Expression == whole) && !InNameOf(whole))
            {
                // A method group such as Func<string, string?> read = rm.GetString reads resources whenever the delegate runs, and the later
                // call binds to the delegate's Invoke, so record the read here with any key.
                var receiver = whole switch
                {
                    MemberAccessExpressionSyntax access => access.Expression,
                    MemberBindingExpressionSyntax binding => binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression,
                    _ => null
                };
                string? groupBase = null;
                if (IsNamed(groupOwner, "System.Resources.ResourceManager") && groupMethod.Name is "GetString" or "GetObject" or "GetStream" or "GetResourceSet")
                {
                    groupBase = ResolveResourceManagerBaseName(receiver);
                }
                else if (IsStringLocalizer(groupOwner) && groupMethod.Name is "GetString" or "GetAllStrings")
                {
                    var receiverType = receiver != null ? model.GetTypeInfo(receiver, token).Type : groupOwner;
                    groupBase = ResolveLocalizerBaseName(receiverType ?? groupOwner);
                }
                else if (IsNamed(groupOwner, "System.Reflection.Assembly") && groupMethod.Name is "GetManifestResourceStream" or "GetManifestResourceNames")
                {
                    groupBase = "*";
                }

                if (groupBase != null)
                {
                    (member.Resources ??= new(StringComparer.Ordinal)).Add(groupBase + "::*");
                }

                return;
            }

            if (expression is InvocationExpressionSyntax call && symbol is IMethodSymbol method && method.ContainingType is { } owner)
            {
                if (IsNamed(owner, "System.Resources.ResourceManager"))
                {
                    if (method.Name is "GetString" or "GetObject" or "GetStream")
                    {
                        var baseName = ResolveResourceManagerBaseName(ReceiverExpression(call.Expression));
                        var key = call.ArgumentList.Arguments.FirstOrDefault()?.Expression is { } keyExpr &&
                                  model.GetConstantValue(keyExpr, token) is { HasValue: true, Value: string literal }
                            ? literal : "*";
                        (member.Resources ??= new(StringComparer.Ordinal)).Add(baseName + "::" + key);
                    }
                    else if (method.Name == "GetResourceSet")
                    {
                        var baseName = ResolveResourceManagerBaseName(ReceiverExpression(call.Expression));
                        (member.Resources ??= new(StringComparer.Ordinal)).Add(baseName + "::*");
                    }
                }
                else if (IsStringLocalizer(owner))
                {
                    var receiverType = ReceiverExpression(call.Expression) is { } recv ? model.GetTypeInfo(recv, token).Type : owner;
                    var baseName = ResolveLocalizerBaseName(receiverType ?? owner);
                    if (method.Name == "GetString")
                    {
                        var key = call.ArgumentList.Arguments.FirstOrDefault()?.Expression is { } keyExpr &&
                                  model.GetConstantValue(keyExpr, token) is { HasValue: true, Value: string literal }
                            ? literal : "*";
                        (member.Resources ??= new(StringComparer.Ordinal)).Add(baseName + "::" + key);
                    }
                    else if (method.Name == "GetAllStrings")
                    {
                        (member.Resources ??= new(StringComparer.Ordinal)).Add(baseName + "::*");
                    }
                }
                else if (IsNamed(owner, "System.Reflection.Assembly") && method.Name is "GetManifestResourceStream" or "GetManifestResourceNames")
                {
                    var baseName = "*";
                    if (method.Name == "GetManifestResourceStream" && call.ArgumentList.Arguments.FirstOrDefault()?.Expression is { } arg &&
                        model.GetConstantValue(arg, token) is { HasValue: true, Value: string name })
                    {
                        baseName = name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase) ? name[..^".resources".Length] : name;
                    }

                    (member.Resources ??= new(StringComparer.Ordinal)).Add(baseName + "::*");
                }
            }
            else if (expression is ElementAccessExpressionSyntax or ElementBindingExpressionSyntax &&
                     symbol is IPropertySymbol { IsIndexer: true, ContainingType: { } indexerOwner } && IsStringLocalizer(indexerOwner))
            {
                var recv = expression is ElementAccessExpressionSyntax ea
                    ? ea.Expression
                    : expression.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression;
                var receiverType = recv != null ? model.GetTypeInfo(recv, token).Type : indexerOwner;
                var baseName = ResolveLocalizerBaseName(receiverType ?? indexerOwner);
                var args = expression is ElementAccessExpressionSyntax elem ? elem.ArgumentList.Arguments : ((ElementBindingExpressionSyntax)expression).ArgumentList.Arguments;
                var key = args.FirstOrDefault()?.Expression is { } keyExpr &&
                          model.GetConstantValue(keyExpr, token) is { HasValue: true, Value: string literal }
                    ? literal : "*";
                (member.Resources ??= new(StringComparer.Ordinal)).Add(baseName + "::" + key);
            }

            static ExpressionSyntax? ReceiverExpression(ExpressionSyntax invoked) => invoked switch
            {
                MemberAccessExpressionSyntax access => access.Expression,
                MemberBindingExpressionSyntax binding => binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression,
                _ => null
            };

            static bool IsStringLocalizer(ITypeSymbol type) =>
                IsNamed(type, "Microsoft.Extensions.Localization.IStringLocalizer") ||
                IsNamed(type, "Microsoft.Extensions.Localization.StringLocalizerExtensions") ||
                type.AllInterfaces.Any(i => IsNamed(i, "Microsoft.Extensions.Localization.IStringLocalizer"));

            // IStringLocalizer<T> reads resources named after T, but AddLocalization's ResourcesPath inserts a folder between the
            // root namespace and the rest of T's name (Lib.Greeter reads Lib.Resources.Greeter). Only T's simple name is certain, and
            // ResxImpact.Matches accepts a changed base name that ends with it.
            static string ResolveLocalizerBaseName(ITypeSymbol type)
            {
                if (type is INamedTypeSymbol named)
                {
                    if (IsNamed(named, "Microsoft.Extensions.Localization.IStringLocalizer") && named.TypeArguments is [var arg])
                    {
                        return LocalizerName(arg);
                    }

                    foreach (var iface in named.AllInterfaces)
                    {
                        if (IsNamed(iface, "Microsoft.Extensions.Localization.IStringLocalizer") && iface.TypeArguments is [var ifaceArg])
                        {
                            return LocalizerName(ifaceArg);
                        }
                    }
                }

                return "*";
            }

            // A type parameter is only bound by a caller, and reads are indexed from the generic declaration, so any resource can be read.
            static string LocalizerName(ITypeSymbol arg) =>
                arg is ITypeParameterSymbol or IErrorTypeSymbol || arg.Name.Length == 0 ? "*" : arg.Name;
        }

        private string ResolveResourceManagerBaseName(ExpressionSyntax? receiver)
        {
            if (receiver == null)
            {
                return "*";
            }

            while (receiver is ParenthesizedExpressionSyntax paren)
            {
                receiver = paren.Expression;
            }

            if (receiver is BaseObjectCreationExpressionSyntax direct)
            {
                return ExtractResourceManagerBaseName(direct, model) ?? "*";
            }

            var target = model.GetSymbolInfo(receiver, token).Symbol;
            if (target == null)
            {
                return "*";
            }

            if (_resourceBaseNames.TryGetValue(target, out var cached))
            {
                return cached;
            }

            var resolved = ResolveFromSymbol(target);
            _resourceBaseNames[target] = resolved;
            return resolved;

            // A receiver has a known base name only when every value it can hold comes from a construction with that name. A local can
            // be assigned anywhere in its member, a field or property anywhere in its type, and from outside the type when it is
            // writable there. Values that flow through locals and private fields of the scope, such as the lazy field of a
            // strongly-typed Designer.cs, are followed; any other value, such as a parameter or a call, leaves the name unknown.
            string ResolveFromSymbol(ISymbol symbol)
            {
                if (symbol is not (ILocalSymbol or IFieldSymbol or IPropertySymbol) || WritableOutside(symbol))
                {
                    return "*";
                }

                var scopes = new List<SyntaxNode>();
                if (symbol is ILocalSymbol)
                {
                    foreach (var reference in symbol.DeclaringSyntaxReferences)
                    {
                        var declarator = reference.GetSyntax(token);
                        if (declarator.Ancestors().FirstOrDefault(node => node is MemberDeclarationSyntax or AccessorDeclarationSyntax ||
                                node is GlobalStatementSyntax) is not { } member)
                        {
                            return "*";
                        }

                        scopes.Add(member is GlobalStatementSyntax ? member.SyntaxTree.GetRoot(token) : member);
                    }
                }
                else
                {
                    scopes.AddRange(symbol.ContainingType.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(token)));
                }

                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var scope in scopes)
                {
                    var semantic = scope.SyntaxTree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(scope.SyntaxTree);
                    foreach (var node in scope.DescendantNodes())
                    {
                        ExpressionSyntax? value;
                        ITypeSymbol? targetType;
                        switch (node)
                        {
                            case VariableDeclaratorSyntax { Initializer.Value: var init } declarator:
                                value = init;
                                targetType = (semantic.GetDeclaredSymbol(declarator, token) as ILocalSymbol)?.Type ??
                                             (semantic.GetDeclaredSymbol(declarator, token) as IFieldSymbol)?.Type;
                                break;
                            case PropertyDeclarationSyntax property:
                                targetType = semantic.GetDeclaredSymbol(property, token)?.Type;
                                if (property.Initializer?.Value is { } propertyInit && !Accepts(propertyInit, targetType))
                                {
                                    return "*";
                                }

                                value = property.ExpressionBody?.Expression;
                                break;
                            case ArrowExpressionClauseSyntax { Parent: AccessorDeclarationSyntax { Parent.Parent: PropertyDeclarationSyntax owner } } arrow:
                                value = arrow.Expression;
                                targetType = semantic.GetDeclaredSymbol(owner, token)?.Type;
                                break;
                            case ReturnStatementSyntax { Expression: { } returned } when
                                returned.Ancestors().FirstOrDefault(n => n is AccessorDeclarationSyntax or BaseMethodDeclarationSyntax or
                                    LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax) is AccessorDeclarationSyntax { Parent.Parent: PropertyDeclarationSyntax owner }:
                                value = returned;
                                targetType = semantic.GetDeclaredSymbol(owner, token)?.Type;
                                break;
                            case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } deconstruction when
                                deconstruction.Left.DescendantNodesAndSelf().OfType<ExpressionSyntax>()
                                    .Any(element => element is not (TupleExpressionSyntax or DeclarationExpressionSyntax) &&
                                                    IsResourceManager(semantic.GetTypeInfo(element, token).Type)):
                                // A deconstruction, (rm, _) = (new ResourceManager(...), 0), writes a manager that its tuple type hides.
                                return "*";
                            case AssignmentExpressionSyntax assignment:
                                value = assignment.Right;
                                targetType = semantic.GetTypeInfo(assignment.Left, token).Type;
                                break;
                            case ForEachStatementSyntax loop when IsResourceManager((semantic.GetDeclaredSymbol(loop, token) as ILocalSymbol)?.Type):
                                return "*";
                            case SingleVariableDesignationSyntax designation when
                                IsResourceManager((semantic.GetDeclaredSymbol(designation, token) as ILocalSymbol)?.Type):
                                // A pattern, out or deconstruction variable holds a value that comes from elsewhere.
                                return "*";
                            case ArgumentSyntax { RefKindKeyword.RawKind: not (int)SyntaxKind.None } byRef when
                                IsResourceManager(semantic.GetTypeInfo(byRef.Expression, token).Type):
                                // A ref or out argument can store any manager.
                                return "*";
                            default:
                                continue;
                        }

                        if (value != null && !Accepts(value, targetType))
                        {
                            return "*";
                        }

                        bool Accepts(ExpressionSyntax candidate, ITypeSymbol? type)
                        {
                            if (!IsResourceManager(type))
                            {
                                return true;
                            }

                            while (candidate is ParenthesizedExpressionSyntax inner)
                            {
                                candidate = inner.Expression;
                            }

                            switch (candidate)
                            {
                                case BaseObjectCreationExpressionSyntax creation when ExtractResourceManagerBaseName(creation, semantic) is { } name:
                                    names.Add(name);
                                    return true;
                                case LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression }:
                                    return true;
                                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } coalesce:
                                    return Accepts(coalesce.Left, type) && Accepts(coalesce.Right, type);
                                case ConditionalExpressionSyntax conditional:
                                    return Accepts(conditional.WhenTrue, type) && Accepts(conditional.WhenFalse, type);
                                case AssignmentExpressionSyntax nested:
                                    return Accepts(nested.Right, type);
                                default:
                                    // A local or field of this scope holds only the values the scope assigns it, which this loop checks too.
                                    // A member scans only its own body, so a field that a local reads gets its values from its own scan.
                                    return semantic.GetSymbolInfo(candidate, token).Symbol switch
                                    {
                                        ILocalSymbol => true,
                                        IFieldSymbol field when symbol is ILocalSymbol => FieldName(field),
                                        IFieldSymbol field => SymbolEqualityComparer.Default.Equals(field.ContainingType, symbol.ContainingType) &&
                                                              !WritableOutside(field),
                                        IPropertySymbol property => SymbolEqualityComparer.Default.Equals(property, symbol),
                                        _ => false
                                    };

                                    bool FieldName(IFieldSymbol field)
                                    {
                                        if (!_resourceBaseNames.TryGetValue(field, out var fieldName))
                                        {
                                            fieldName = ResolveFromSymbol(field);
                                            _resourceBaseNames[field] = fieldName;
                                        }

                                        if (fieldName == "*")
                                        {
                                            return false;
                                        }

                                        names.Add(fieldName);
                                        return true;
                                    }
                            }
                        }
                    }
                }

                return names.Count == 1 ? names.First() : "*";
            }

            static bool IsResourceManager(ITypeSymbol? type) => type != null && IsNamed(type, "System.Resources.ResourceManager");

            // Code of another type can assign a field or property that it can see and write.
            static bool WritableOutside(ISymbol symbol) => symbol switch
            {
                IFieldSymbol field => !field.IsConst && !field.IsReadOnly && field.DeclaredAccessibility != Accessibility.Private,
                IPropertySymbol property => property.SetMethod is { DeclaredAccessibility: not Accessibility.Private },
                _ => false
            };

            string? ExtractResourceManagerBaseName(BaseObjectCreationExpressionSyntax creation, SemanticModel semantic)
            {
                if (semantic.GetTypeInfo(creation, token).Type is not { } createdType || !IsNamed(createdType, "System.Resources.ResourceManager"))
                {
                    return null;
                }

                // Every constructor takes the base name, or the type that names it, as its first parameter. Named arguments can
                // come in any order, so the argument is found by the parameter it binds to.
                if (creation.ArgumentList is not { Arguments: { Count: > 0 } arguments } ||
                    FirstParameterArgument(arguments, semantic.GetSymbolInfo(creation, token).Symbol as IMethodSymbol) is not { } firstArg)
                {
                    return null;
                }

                if (semantic.GetConstantValue(firstArg, token) is { HasValue: true, Value: string literal } && literal.Length > 0)
                {
                    return literal;
                }

                if (firstArg is TypeOfExpressionSyntax typeOf && semantic.GetTypeInfo(typeOf.Type, token).Type is INamedTypeSymbol { TypeKind: not TypeKind.Error } resourceSource)
                {
                    // ResourceManager(Type) uses Type.Namespace + "." + Type.Name: the namespace and the metadata name, so a nested
                    // type drops its containing types and a generic type keeps its arity suffix (Box`1).
                    var ns = resourceSource.ContainingNamespace is { IsGlobalNamespace: false } containing ? containing.ToDisplayString() + "." : "";
                    return ns + resourceSource.MetadataName;
                }

                return null;
            }

            static ExpressionSyntax? FirstParameterArgument(SeparatedSyntaxList<ArgumentSyntax> arguments, IMethodSymbol? constructor)
            {
                for (var i = 0; i < arguments.Count; i++)
                {
                    var argument = arguments[i];
                    if (argument.NameColon is { } nameColon)
                    {
                        var name = nameColon.Name.Identifier.ValueText;
                        // Without the bound constructor, only the names its first parameter has in some overload.
                        if (constructor is { Parameters.Length: > 0 } ? constructor.Parameters[0].Name == name : name is "baseName" or "resourceSource")
                        {
                            return argument.Expression;
                        }
                    }
                    else if (i == 0)
                    {
                        // A positional argument binds to the parameter at its position, also before named ones.
                        return argument.Expression;
                    }
                }

                return null;
            }
        }

        // Type.GetType with a constant name finds one known type.
        private bool NamesKnownType(Member member, ExpressionSyntax expression, ISymbol? symbol)
        {
            if (symbol is not IMethodSymbol { Name: "GetType", IsStatic: true } method || !IsNamed(method.ContainingType, "System.Type"))
            {
                return false;
            }

            // Both the invocation and the method name bind to the method.
            var invocation = expression as InvocationExpressionSyntax ?? expression.Ancestors().OfType<InvocationExpressionSyntax>()
                .FirstOrDefault(call => call.Expression == expression || call.Expression is MemberAccessExpressionSyntax access && access.Name == expression);
            if (invocation?.ArgumentList.Arguments.FirstOrDefault()?.Expression is not { } argument ||
                model.GetConstantValue(argument, token) is not { HasValue: true, Value: string name })
            {
                return false;
            }

            var parts = name.Split(',', 2);
            // A platform assembly cannot declare a type of this repository, even if this target cannot resolve it.
            // The type is asked for as typeof asks for it, such as by a method that dispatches on it.
            var found = model.Compilation.GetTypeByMetadataName(parts[0].Trim());
            if (parts.Length == 2 && parts[1].Trim().Split(',')[0] is var assembly &&
                (assembly.StartsWith("System.", StringComparison.Ordinal) || assembly is "System" or "mscorlib" or "netstandard"))
            {
                if (found != null)
                {
                    AddAsks(member, [found]);
                }

                return true;
            }

            if (found is not { } type)
            {
                return false;
            }

            AddNames(member.Names, [type]);
            AddAsks(member, [type]);
            return true;
        }

        // The expression that a member's name stands for: x.BaseType for BaseType, and x.GetElementType() for GetElementType.
        private static ExpressionSyntax Whole(ExpressionSyntax expression)
        {
            if (expression.Parent is MemberAccessExpressionSyntax access && access.Name == expression ||
                expression.Parent is MemberBindingExpressionSyntax binding && binding.Name == expression)
            {
                expression = (ExpressionSyntax)expression.Parent;
            }

            if (expression.Parent is InvocationExpressionSyntax call && call.Expression == expression)
            {
                expression = call;
            }

            // x.BaseType!.Name and (x.BaseType).Name read the name as x.BaseType.Name does.
            while (expression.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
            {
                expression = (ExpressionSyntax)expression.Parent;
            }

            return expression;
        }

        // The type of a value at run time: a boxed int? is an int, so its GetType is typeof(int).
        [return: NotNullIfNotNull(nameof(type))]
        private static ITypeSymbol? Unwrapped(ITypeSymbol? type) =>
            type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] } ? underlying : type;

        // A value whose type is all that it can have at run time: a value type, a sealed type, or an array of such, since arrays are covariant.
        private static bool Exact(ITypeSymbol type) => type is IArrayTypeSymbol array ? Exact(array.ElementType) : type.IsValueType || type.IsSealed;

        // A member that hands on types, as a Type or a sequence of them.
        private static bool HandsOnTypes(ISymbol symbol) => (symbol switch
        {
            IMethodSymbol method => method.ReturnType,
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            _ => null
        }) is { } type && (IsType(type) || type is IArrayTypeSymbol { ElementType: var element } && IsType(element) ||
            type.AllInterfaces.Append(type).OfType<INamedTypeSymbol>().Any(sequence =>
                IsNamed(sequence, "System.Collections.Generic.IEnumerable") && sequence.TypeArguments is [var item] && IsType(item)));

        private static bool IsType(ITypeSymbol type) => IsNamed(type, "System.Type") || IsNamed(type, "System.Reflection.TypeInfo");

        // Reading the name of a run-time type or comparing it cannot run its members. Any other use can.
        private static bool OnlyIdentifiesType(ExpressionSyntax expression, SemanticModel model, CancellationToken token) => expression.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText is "Name" or "FullName" or "Namespace" or "AssemblyQualifiedName" or
                "ToString" or "Equals" or "GetHashCode" or "IsAssignableFrom" or "IsAssignableTo" or "IsSubclassOf" or "IsInstanceOfType",
            // A user-defined operator receives the type and can do anything with it.
            BinaryExpressionSyntax binary => (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression)) &&
                ComparesIdentity(model.GetSymbolInfo(binary, token).Symbol),
            // FormattableString, IFormattable and custom handlers keep the value itself.
            InterpolationSyntax { Parent: InterpolatedStringExpressionSyntax text } => model.GetTypeInfo(text, token).ConvertedType?.SpecialType == SpecialType.System_String,
            ExpressionStatementSyntax => true,
            _ => false
        };

        private static bool ComparesIdentity(ISymbol? comparison) => comparison is IMethodSymbol { MethodKind: MethodKind.BuiltinOperator } ||
            comparison is IMethodSymbol { ContainingType: { } declaring } &&
            (IsNamed(declaring, "System.Type") || IsNamed(declaring, "System.Reflection.MemberInfo") || declaring.SpecialType == SpecialType.System_Object);

        // A member that reflection found, or a collection of them.
        private static bool CarriesMember(ITypeSymbol? type) => type switch
        {
            IArrayTypeSymbol array => CarriesMember(array.ElementType),
            // A handle can become the member again, as MethodBase.GetMethodFromHandle does.
            INamedTypeSymbol named => Bases(named).Any(current => IsNamed(current, "System.Reflection.MemberInfo")) || IsNamed(named, "System.RuntimeMethodHandle") ||
                named.TypeArguments.Any(CarriesMember),
            _ => false
        };

        // Whether the value of an expression leaves the code that has it. Kept in a local, read for metadata, compared or written
        // into text, it runs nothing. A local that is handed on later is an expression of its own.
        private bool Escapes(ExpressionSyntax expression)
        {
            // A type written in code, such as the var of a local, is no value.
            if (expression is TypeSyntax && model.GetSymbolInfo(expression, token).Symbol is ITypeSymbol)
            {
                return false;
            }

            var value = (SyntaxNode)expression;
            while (value.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } ||
                   value.Parent is ConditionalExpressionSyntax conditional && conditional.Condition != value ||
                   value.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression })
            {
                value = value.Parent;
            }

            return value.Parent switch
            {
                MemberAccessExpressionSyntax access when access.Expression == value => ReceivedBy(access.Parent as InvocationExpressionSyntax),
                ConditionalAccessExpressionSyntax conditional when conditional.Expression == value =>
                    ReceivedBy(conditional.WhenNotNull as InvocationExpressionSyntax ?? conditional.WhenNotNull.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault()),
                ArgumentSyntax { Parent.Parent: ExpressionSyntax call } => model.GetSymbolInfo(call, token).Symbol is not IMethodSymbol callee || !ReadsMetadata(callee),
                // A local keeps it unless the local's type hides it, as object does.
                EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax or ForStatementSyntax or UsingStatementSyntax } } =>
                    Hidden(),
                AssignmentExpressionSyntax assignment when assignment.Right == value => model.GetSymbolInfo(assignment.Left, token).Symbol switch
                {
                    IDiscardSymbol => false,
                    ILocalSymbol => Hidden(),
                    _ => true
                },
                AssignmentExpressionSyntax => false,
                // Text keeps only the name. A FormattableString or a handler of its own keeps the value.
                InterpolationSyntax { Parent: InterpolatedStringExpressionSyntax text } =>
                    model.GetTypeInfo(text, token).ConvertedType?.SpecialType is not (SpecialType.System_String or SpecialType.System_Object),
                // A pattern that binds the value itself to a variable whose type hides it, as object does, hands it on. A
                // variable bound to one of its properties holds that property only.
                IsPatternExpressionSyntax or SwitchStatementSyntax or SwitchExpressionSyntax => value.Parent.DescendantNodes()
                    .OfType<SingleVariableDesignationSyntax>().Any(designation => BindsValue(designation) &&
                        model.GetDeclaredSymbol(designation, token) is ILocalSymbol bound && !CarriesMember(bound.Type)),
                ExpressionStatementSyntax => false,
                BinaryExpressionSyntax binary => !binary.IsKind(SyntaxKind.EqualsExpression) && !binary.IsKind(SyntaxKind.NotEqualsExpression) &&
                    !binary.IsKind(SyntaxKind.IsExpression) && !binary.IsKind(SyntaxKind.AsExpression) || RunsOperator(binary),
                PrefixUnaryExpressionSyntax or CastExpressionSyntax => false,
                // Each element goes into the loop variable, which hides it if its type does, as object does.
                ForEachStatementSyntax loop => model.GetDeclaredSymbol(loop, token) is not ILocalSymbol element || !CarriesMember(element.Type),
                ElementAccessExpressionSyntax or TypeOfExpressionSyntax => false,
                _ => true
            };

            static bool BindsValue(SyntaxNode designation)
            {
                for (var node = designation.Parent; node != null; node = node.Parent)
                {
                    switch (node)
                    {
                        // An element of a list pattern is a member of the collection too.
                        case ListPatternSyntax:
                            continue;
                        case SubpatternSyntax or PositionalPatternClauseSyntax or PropertyPatternClauseSyntax:
                            return false;
                        case PatternSyntax:
                            continue;
                        default:
                            return node is IsPatternExpressionSyntax or CasePatternSwitchLabelSyntax or SwitchExpressionArmSyntax;
                    }
                }

                return false;
            }

            bool Hidden() => value is ExpressionSyntax stored && !CarriesMember(model.GetTypeInfo(stored, token).ConvertedType);

            // A call on the value: only an extension method that is not reflection receives it.
            bool ReceivedBy(InvocationExpressionSyntax? call) => call != null && model.GetSymbolInfo(call, token).Symbol is IMethodSymbol { ReducedFrom: not null } callee &&
                !ReadsMetadata(callee);
        }

        // Reflection that only reads metadata, such as MemberInfo.IsDefined or Type.GetMethod. Running a member is recognized
        // apart from this. MethodInvoker.Create makes something that runs the member, which can be handed on.
        private static bool ReadsMetadata(IMethodSymbol method) => method.ContainingType is { } type &&
            (IsNamed(type, "System.Type") || IsNamed(type, "System.Attribute") ||
                type.ContainingNamespace?.ToDisplayString() == "System.Reflection" && !IsNamed(type, "System.Reflection.MethodInvoker") &&
                !IsNamed(type, "System.Reflection.ConstructorInvoker"));

        private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                yield return current;
            }
        }

        // Runs a member that reflection found.
        private static bool InvokesMembers(ISymbol symbol) => symbol is IMethodSymbol { ContainingType: { } type } method &&
            (method.Name == "Invoke" && (IsNamed(type, "System.Reflection.MethodBase") || IsNamed(type, "System.Reflection.MethodInfo") ||
                    IsNamed(type, "System.Reflection.ConstructorInfo") || IsNamed(type, "System.Reflection.MethodInvoker") ||
                    IsNamed(type, "System.Reflection.ConstructorInvoker")) ||
                method.Name == "InvokeMember" && IsNamed(type, "System.Type") ||
                method.Name == "CreateDelegate" && (IsNamed(type, "System.Delegate") || IsNamed(type, "System.Reflection.MethodInfo")) ||
                // A pointer to the code of the method, which unsafe code can call.
                method.Name == "GetFunctionPointer" && IsNamed(type, "System.RuntimeMethodHandle"));

        private static bool FindsMembers(ISymbol symbol) =>
            IsNamed(symbol.ContainingType, "System.Type") && !symbol.IsStatic && symbol.Name is "GetMethod" or "GetMethods" or "GetProperty" or "GetProperties" or
                "GetConstructor" or "GetConstructors" or "GetEvent" or "GetEvents" or "GetMember" or "GetMembers" or
                "FindMembers" or "InvokeMember" or "GetInterfaceMap" ||
            IsNamed(symbol.ContainingType, "System.Reflection.TypeInfo") && symbol.Name.StartsWith("Declared", StringComparison.Ordinal) && symbol.Name != "DeclaredFields" ||
            IsNamed(symbol.ContainingType, "System.Reflection.TypeInfo") && symbol.Name.StartsWith("GetDeclared", StringComparison.Ordinal) && symbol.Name != "GetDeclaredField" ||
            IsNamed(symbol.ContainingType, "System.Reflection.RuntimeReflectionExtensions") && symbol.Name is not ("GetRuntimeField" or "GetRuntimeFields" or "GetMethodInfo");

        private static bool FindsFields(ISymbol symbol) =>
            IsNamed(symbol.ContainingType, "System.Type") && !symbol.IsStatic && symbol.Name is "GetField" or "GetFields" ||
            IsNamed(symbol.ContainingType, "System.Reflection.TypeInfo") && symbol.Name is "DeclaredFields" or "GetDeclaredField" ||
            IsNamed(symbol.ContainingType, "System.Reflection.RuntimeReflectionExtensions") && symbol.Name is "GetRuntimeField" or "GetRuntimeFields";

        private static TypeOfExpressionSyntax? TypeOfReceiver(ExpressionSyntax expression) =>
            (expression as MemberAccessExpressionSyntax ?? (expression as InvocationExpressionSyntax)?.Expression as MemberAccessExpressionSyntax ??
                expression.Parent as MemberAccessExpressionSyntax)?.Expression as TypeOfExpressionSyntax;

        private void AddDeconstruction(Member member, DeconstructionInfo info)
        {
            AddSymbol(member, info.Method);
            AddSymbol(member, info.Conversion?.MethodSymbol);
            foreach (var nested in info.Nested)
            {
                AddDeconstruction(member, nested);
            }
        }

        private void AddDisposal(Member member, ITypeSymbol? type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var method in current.GetMembers("Dispose").Concat(current.GetMembers("DisposeAsync")))
                {
                    AddSymbol(member, method);
                }
            }
        }

        private void AddSymbol(Member member, ISymbol? symbol, ExpressionSyntax? expression = null)
        {
            // A generic parameter hides the assembly from the signature, and from the calls that generic code in the source makes.
            if (symbol?.ContainingType is { } owner && !InFramework(owner) && HidesAssembly(symbol))
            {
                member.Unknown ??= owner.ToDisplayString() + "." + symbol.Name;
            }

            // A type argument of any member it reaches, of a library or of the repository, which can pass it on to a library, as in
            // Resolve<string>(), Registry<string>.Resolve or a generic helper of the repository that calls Registry.Resolve<T>().
            if (symbol?.ContainingType is { } declaring && (declaring.IsGenericType || declaring.ContainingType != null))
            {
                AddAsks(member, AllTypeArguments(declaring));
            }

            // What a library member gives back, as in string Registry.ResolveString(), which can come from a registration for it.
            // Not an open type of libraries, such as the List<T> of ToList() in a generic helper: most of those ask for nothing.
            if (symbol is IMethodSymbol { ReturnsVoid: false } or IPropertySymbol or IFieldSymbol && !InSource(symbol))
            {
                AddAsks(member, [symbol switch { IMethodSymbol called => called.ReturnType, IPropertySymbol property => property.Type, _ => ((IFieldSymbol)symbol).Type }], open: false);
            }

            if (symbol is IMethodSymbol method)
            {
                AddNames(member.Names, method.TypeArguments);
                AddAsks(member, method.TypeArguments);
                symbol = method.ReducedFrom ?? method;
            }

            if (symbol is IFieldSymbol { IsConst: true, ContainingType: not null } && InSource(symbol))
            {
                // Its value can come from another constant.
                member.Calls.Add(Key(symbol));
            }

            if (symbol?.ContainingType is not { } type || symbol is not (IMethodSymbol or IPropertySymbol or IEventSymbol or IFieldSymbol { IsConst: false }) ||
                symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.BuiltinOperator })
            {
                return;
            }

            // The compiler uses awaiters and enumerators that no expression in the source shows.
            AddStruct(member, symbol is IMethodSymbol { ReturnType: var result } ? result : (symbol as IPropertySymbol)?.Type);
            AddNames(member.Names, type.TypeArguments);
            symbol = symbol.OriginalDefinition;
            if (!InSource(symbol))
            {
                AddExternal(member, symbol, expression);
                return;
            }

            member.Calls.Add(Key(symbol));
            if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor })
            {
                member.Creates.Add(TypeKey(type));
            }

            if (type.TypeKind == TypeKind.Interface || symbol.IsVirtual || symbol.IsAbstract || symbol.IsOverride)
            {
                member.Dispatches.Add(Key(symbol));
            }
        }

        // A struct can exist without a constructor call: default, an array element or an unassigned field.
        private void AddStruct(Member member, ITypeSymbol? type)
        {
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Struct } value && InSource(value))
            {
                member.Creates.Add(TypeKey(value));
            }
        }

        // Calls that find types or members without naming them.
        private void AddExternal(Member member, ISymbol symbol, ExpressionSyntax? expression)
        {
            var type = symbol.ContainingType;
            var owner = type.OriginalDefinition.ToDisplayString().Split('<')[0];
            var name = symbol.Name;
            if (owner == "Microsoft.EntityFrameworkCore.ModelBuilder" && name == "ApplyConfigurationsFromAssembly")
            {
                // Documented to create exactly the IEntityTypeConfiguration types.
                if (NamedAssembly(expression) is { } assembly)
                {
                    (member.ConfiguresModelFrom ??= new(StringComparer.OrdinalIgnoreCase)).Add(assembly);
                }
                else
                {
                    member.ConfiguresModel = true;
                }

                return;
            }

            if (owner == "System.Reflection.Assembly" && name is "GetType" or "GetTypes" or "GetExportedTypes" or "GetForwardedTypes" or "DefinedTypes" or "ExportedTypes" ||
                owner == "System.Reflection.Module" && name is "GetType" or "GetTypes" or "FindTypes")
            {
                member.ListsTypes ??= owner + "." + name;
                return;
            }

            // MVC and Razor find controllers, pages and components in the application's assemblies.
            if (owner.StartsWith("Microsoft.", StringComparison.Ordinal) && LibrarySearch.FindsMvcTypes(name))
            {
                member.FindsMvcTypes ??= owner + "." + name;
                return;
            }

            var searches = owner switch
            {
                "System.Reflection.Assembly" => name is "CreateInstance" or "EntryPoint",
                "System.Type" => symbol.IsStatic ? name is "GetType" or "GetTypeFromProgID" or "GetTypeFromCLSID" : name is "GetNestedType" or "GetNestedTypes",
                "System.Reflection.Module" => name is "GetMethod" or "GetMethods" ||
                    name.StartsWith("Resolve", StringComparison.Ordinal),
                "System.Delegate" => name == "CreateDelegate" && symbol is IMethodSymbol create &&
                    create.Parameters.Any(parameter => parameter.Type.SpecialType == SpecialType.System_String),
                "System.Activator" or "System.AppDomain" => symbol is IMethodSymbol { Parameters: [{ Type.SpecialType: SpecialType.System_String }, ..] },
                "System.Diagnostics.Process" => name == "Start",
                "System.ComponentModel.Composition.Hosting.AssemblyCatalog" or "System.ComponentModel.Composition.Hosting.DirectoryCatalog" or
                    "System.ComponentModel.Composition.Hosting.ApplicationCatalog" => symbol is IMethodSymbol { MethodKind: MethodKind.Constructor },
                // These read attributes or embedded files.
                "System.Reflection.CustomAttributeExtensions" or "System.Resources.ResourceManager" => false,
                _ when owner.StartsWith("Microsoft.Extensions.FileProviders.", StringComparison.Ordinal) ||
                    owner.StartsWith("Microsoft.Extensions.Configuration.", StringComparison.Ordinal) => false,
                _ => symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } &&
                        (StartsApplication(type) || !owner.StartsWith("Microsoft.", StringComparison.Ordinal) && ExtendsMvc(type)) ||
                    symbol is IMethodSymbol called && (called.Parameters.Any(parameter => HoldsAssembly(parameter.Type)) || SearchesAssembly(called))
            };
            if (searches)
            {
                member.Unknown ??= owner + "." + name;
            }
        }

        // The assembly of X when the first parameter gets typeof(X).Assembly. The expression is the call or the method name inside it.
        private string? NamedAssembly(ExpressionSyntax? expression)
        {
            var name = expression?.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax ? expression.Parent : expression;
            var call = expression as InvocationExpressionSyntax ?? (name?.Parent is InvocationExpressionSyntax parent && parent.Expression == name ? parent : null);
            return call != null && model.GetOperation(call, token) is IInvocationOperation invocation &&
                invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value is IPropertyReferenceOperation
                {
                    Property: { Name: "Assembly", ContainingType: var owner },
                    Instance: ITypeOfOperation { TypeOperand: INamedTypeSymbol { TypeKind: not TypeKind.Error } type }
                } && IsNamed(owner, "System.Type") ? type.ContainingAssembly?.Name : null;
        }

        private static bool InFramework(IMethodSymbol method) => method.ContainingType is { } type && InFramework(type);

        private static bool InFramework(INamedTypeSymbol type) => type.ContainingNamespace.ToDisplayString() is var space &&
            (space == "System" || space.StartsWith("System.", StringComparison.Ordinal) || space.StartsWith("TUnit.", StringComparison.Ordinal));

        // The type arguments of the method and of every type that contains it.
        private static bool HidesAssembly(ISymbol symbol)
        {
            if (symbol is IMethodSymbol method && method.TypeArguments.Any(HoldsAssembly))
            {
                return true;
            }

            for (var type = symbol.ContainingType; type != null; type = type.ContainingType)
            {
                if (type.TypeArguments.Any(HoldsAssembly))
                {
                    return true;
                }
            }

            return false;
        }

        private bool SearchesAssembly(IMethodSymbol method)
        {
            if (InFramework(method))
            {
                return false;
            }

            if (method.Name.Contains("Assembl", StringComparison.Ordinal) || LibrarySearch.FindsMvcTypes(method.Name))
            {
                return true;
            }

            // Other libraries can search for handlers or endpoints when they register themselves, if their code can search at all (#8320).
            // Many of them do so in a namespace of Microsoft, so only the assembly tells whose code it is.
            return !LibrarySearch.InFramework(method.ContainingAssembly.Identity) && method.TypeParameters.Length == 0 &&
                method is { IsExtensionMethod: true, Parameters: [var receiver, ..] } &&
                IsNamed(receiver.Type, "Microsoft.Extensions.DependencyInjection.IServiceCollection") &&
                LibrarySearch.CanFindTypes(model.Compilation, method.ContainingAssembly);
        }

        private static bool HoldsAssembly(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => HoldsAssembly(array.ElementType),
            INamedTypeSymbol named => IsNamed(named, "System.Reflection.Assembly") || IsNamed(named, "System.Reflection.Module") || named.TypeArguments.Any(HoldsAssembly),
            _ => false
        };

        // The application runs its own entry point or another process, where calls leave no trace in the test.
        private static bool StartsApplication(INamedTypeSymbol type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (IsNamed(current, "Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory"))
                {
                    return true;
                }
            }

            return type.AllInterfaces.Any(contract => IsNamed(contract, "Aspire.Hosting.IProjectMetadata"));
        }
    }
}
