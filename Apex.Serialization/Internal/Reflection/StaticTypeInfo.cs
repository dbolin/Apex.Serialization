using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Apex.Serialization.Internal.Reflection
{
    internal static class StaticTypeInfo<T>
    {
        internal static readonly ReferenceForm Form = StaticTypeInfo.CanBeAnotherArrayType(typeof(T))
            ? ReferenceForm.ArrayAsDeclaredOrWithItsType
            : StaticTypeInfo.IsSealedOrHasNoDescendents(typeof(T)) ? ReferenceForm.AsDeclared : ReferenceForm.WithItsType;
        internal static bool IsNullable = typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(Nullable<>);
    }

    internal enum ReferenceForm
    {
        WithItsType,
        AsDeclared,
        ArrayAsDeclaredOrWithItsType,
    }

    internal static class StaticTypeInfo
    {
        private static ConcurrentDictionary<Type, bool> _isSealedOrHasNoDescendantsMap = new ConcurrentDictionary<Type, bool>();

        internal static bool IsSealedOrHasNoDescendents(Type t) => t.IsSealed || HasNoDescendents(t);

        /// <summary>
        /// Whether a value declared as the array type <paramref name="t"/> can be an array of another type.  Every
        /// array type is sealed, yet an array of a class is also an instance of the array type of each class and
        /// interface its element type converts to.  Such an array is written as declared when it is exactly
        /// <paramref name="t"/> and with its type when it isn't, whatever is known to derive from its element type,
        /// so the code generated for an array and the bytes it writes don't depend on which assemblies are loaded.
        /// </summary>
        internal static bool CanBeAnotherArrayType(Type t)
        {
            return t.IsArray && t.GetElementType() is { } elementType
                && (elementType.IsArray ? CanBeAnotherArrayType(elementType) : !elementType.IsSealed);
        }

        /// <summary>
        /// Whether an array of another type is refused where the array type <paramref name="t"/> is declared.  It is
        /// once <paramref name="t"/>'s element type has been answered as a type nothing derives from: the other
        /// array's element type loaded after that answer, and <see cref="CannotReferenceSelf"/> may have relied on
        /// the answer for a type that reaches the array.
        /// </summary>
        internal static bool RulesOutAnotherArrayType(Type t)
        {
            var elementType = t;
            while (elementType.IsArray && elementType.GetElementType() is { } inner)
            {
                elementType = inner;
            }

            return HasNoDescendents(elementType);
        }

        /// <summary>
        /// Whether a value declared as <paramref name="t"/> is always an instance of exactly <paramref name="t"/>, so
        /// that it is written and read without its type.  The answer is given once per type, from the assemblies known
        /// when it is first asked, and code is generated from it: a subclass in an assembly that loads later is refused
        /// when it is written (<see cref="ThrowHelper.ThrowNotTheDeclaredType"/>).
        /// </summary>
        internal static bool HasNoDescendents(Type t)
        {
            if (t.IsInterface || t.IsAbstract || typeof(Delegate).IsAssignableFrom(t))
            {
                return false;
            }

            return _isSealedOrHasNoDescendantsMap.GetOrAdd(t, type => type != typeof(object) && !HasSubclass(type));
        }

        private static readonly object _allAssembliesLock = new object();
        private static readonly HashSet<Assembly> _scannedAssemblies = new HashSet<Assembly>();
        private static readonly HashSet<Type> _closedBaseTypes = new HashSet<Type>();
        private static readonly Dictionary<Type, List<Type>> _genericSubclasses = new Dictionary<Type, List<Type>>();

        private static bool HasSubclass(Type type)
        {
            lock (_allAssembliesLock)
            {
                if (_scannedAssemblies.Count == 0)
                {
                    var assemblies = new HashSet<Assembly>();
                    Add(assemblies, Assembly.GetEntryAssembly());
                    assemblies.UnionWith(AppDomain.CurrentDomain.GetAssemblies());
                    foreach (var assembly in assemblies)
                    {
                        Scan(assembly);
                    }
                }

                // A class is most often derived from in its own assembly, which may have loaded after the first scan.
                ScanAssembliesOf(type);

                return _closedBaseTypes.Contains(type)
                    || (type.IsGenericType
                        && _genericSubclasses.TryGetValue(type.GetGenericTypeDefinition(), out var subclasses)
                        && subclasses.Any(x => CanDeriveFrom(x, type)));
            }
        }

        private static void ScanAssembliesOf(Type type)
        {
            Scan(type.Assembly);

            if (type.GetElementType() is { } elementType)
            {
                ScanAssembliesOf(elementType);
            }

            foreach (var argument in type.GenericTypeArguments)
            {
                ScanAssembliesOf(argument);
            }
        }

        private static void Scan(Assembly assembly)
        {
            if (!_scannedAssemblies.Add(assembly))
            {
                return;
            }

            foreach (var type in LoadableTypes(assembly))
            {
                var baseType = type.BaseType;
                if (baseType == null || baseType == typeof(object))
                {
                    continue;
                }

                if (!baseType.ContainsGenericParameters)
                {
                    _closedBaseTypes.Add(baseType);
                    continue;
                }

                var definition = baseType.GetGenericTypeDefinition();

                // System.Private.Xml keeps a List<T> subclass to itself.  Counting such a class would put a type
                // reference on every List<T> written, and an instance of one is refused when it is written.
                if (definition.Assembly == typeof(object).Assembly && type.Assembly != definition.Assembly && !type.IsVisible)
                {
                    continue;
                }

                if (!_genericSubclasses.TryGetValue(definition, out var subclasses))
                {
                    subclasses = new List<Type>();
                    _genericSubclasses.Add(definition, subclasses);
                }

                subclasses.Add(type);
            }
        }

        private static IEnumerable<Type> LoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types.OfType<Type>();
            }
        }

        /// <summary>
        /// Whether <paramref name="subclass"/>, a generic class whose base class is written over its own type
        /// parameters, can be constructed so that its base class is <paramref name="type"/>.
        /// </summary>
        private static bool CanDeriveFrom(Type subclass, Type type)
        {
            var arguments = new Type?[subclass.GetGenericArguments().Length];
            if (subclass.BaseType is not { } baseType || !Matches(baseType, type, arguments))
            {
                return false;
            }

            // A parameter the base class doesn't use can be given any type.
            if (Array.IndexOf(arguments, null) >= 0)
            {
                return true;
            }

            try
            {
                subclass.MakeGenericType(arguments.OfType<Type>().ToArray());
                return true;
            }
            catch (ArgumentException)
            {
                // The arguments break a constraint on the subclass's type parameters.
                return false;
            }
        }

        private static bool Matches(Type pattern, Type type, Type?[] arguments)
        {
            if (pattern.IsGenericParameter)
            {
                var bound = arguments[pattern.GenericParameterPosition];
                arguments[pattern.GenericParameterPosition] = type;
                return bound == null || bound == type;
            }

            if (!pattern.ContainsGenericParameters)
            {
                return pattern == type;
            }

            if (pattern.IsArray)
            {
                return type.IsArray
                    && pattern.IsSZArray == type.IsSZArray
                    && pattern.GetArrayRank() == type.GetArrayRank()
                    && pattern.GetElementType() is { } patternElement
                    && type.GetElementType() is { } element
                    && Matches(patternElement, element, arguments);
            }

            if (!pattern.IsGenericType || !type.IsGenericType || pattern.GetGenericTypeDefinition() != type.GetGenericTypeDefinition())
            {
                return false;
            }

            var patternArguments = pattern.GetGenericArguments();
            var typeArguments = type.GetGenericArguments();
            for (var i = 0; i < patternArguments.Length; ++i)
            {
                if (!Matches(patternArguments[i], typeArguments[i], arguments))
                {
                    return false;
                }
            }

            return true;
        }

        private static void Add(HashSet<Assembly> allAssemblies, Assembly? initial)
        {
            if (initial == null)
            {
                return;
            }

            if (allAssemblies.Add(initial))
            {
                foreach (var referencedAssemblyName in initial.GetReferencedAssemblies())
                {
                    try
                    {
                        var assembly = Assembly.Load(referencedAssemblyName);
                        Add(allAssemblies, assembly);
                    }
                    catch (FileNotFoundException)
                    { }
                    catch (FileLoadException)
                    { }
                }
            }
        }

        /// <summary>
        /// Has to answer false whenever it can't tell: in graph mode the reader builds such an object through a
        /// constructor only after reading the fields that constructor takes, and a reference back to the object that
        /// isn't built yet reads as null.
        /// </summary>
        internal static bool CannotReferenceSelf(Type type, ImmutableSettings settings)
        {
            var testedTypes = new HashSet<Type>();
            return CannotReference(type, type, testedTypes, settings);
        }

        private static bool CannotReference(Type originalType, Type currentType, HashSet<Type> testedTypes, ImmutableSettings settings)
        {
            if (!testedTypes.Add(currentType))
            {
                return true;
            }

            // A write Action can write any object, whatever fields its type declares.
            if (settings.HasCustomSerializer(currentType))
            {
                return false;
            }

            if (currentType.IsArray)
            {
                var elementType = currentType.GetElementType();
                return elementType != null && CannotHold(originalType, elementType, testedTypes, settings);
            }

            foreach (var field in FieldsOfHierarchy(currentType, settings))
            {
                if (!CannotHold(originalType, field.FieldType, testedTypes, settings))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool CannotHold(Type originalType, Type heldType, HashSet<Type> testedTypes, ImmutableSettings settings)
        {
            if (TypeFields.IsPrimitive(heldType, settings) || heldType == typeof(string))
            {
                return true;
            }

            return HasNoDescendents(heldType)
                && !heldType.IsAssignableFrom(originalType)
                && CannotReference(originalType, heldType, testedTypes, settings);
        }

        private static List<FieldInfo> FieldsOfHierarchy(Type type, ImmutableSettings settings)
        {
            if (settings.FlattenClassHierarchy)
            {
                return TypeFields.GetOrderedFields(type, settings);
            }

            var fields = new List<FieldInfo>();
            for (var current = type; current != null; current = current.BaseType)
            {
                fields.AddRange(TypeFields.GetOrderedFields(current, settings));
            }

            return fields;
        }
    }
}
