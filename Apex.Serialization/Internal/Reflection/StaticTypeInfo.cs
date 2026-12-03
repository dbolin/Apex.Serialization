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
        /// Every array type is sealed, yet an array of a class is also an instance of the array type of each class and
        /// interface its element type converts to.  Such an array is written as declared when it is exactly
        /// <paramref name="t"/> and with its type when it isn't, whatever is known to derive from its element type,
        /// so which of the two forms an array takes doesn't depend on which assemblies are loaded.
        /// </summary>
        internal static bool CanBeAnotherArrayType(Type t)
        {
            return t.IsArray && t.GetElementType() is { } elementType
                && (elementType.IsArray ? CanBeAnotherArrayType(elementType) : !elementType.IsSealed);
        }

        /// <summary>
        /// An array of another type is refused where <paramref name="t"/> is declared when <paramref name="t"/>'s
        /// innermost element type is taken for a type nothing derives from (<see cref="HasNoDescendents"/>, which
        /// settles that answer here if nothing asked before): <see cref="CannotReferenceSelf"/> may have relied on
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
        /// A value declared as a class this answers true for is written and read as that class, without its type.  The
        /// answer is given once per type, from the assemblies loaded when it is first asked, and code is generated from
        /// it: an instance of a subclass the answer left out (one whose assembly loads later, or one
        /// <see cref="Scan"/> doesn't count) is refused when it is written
        /// (<see cref="ThrowHelper.ThrowNotTheDeclaredType"/>).  An array's own type is not this function's question:
        /// see <see cref="CanBeAnotherArrayType"/>.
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
                    foreach (var assembly in assemblies)
                    {
                        Scan(assembly);
                    }
                }

                // Assemblies load as their types are first used, so one that defines a subclass may have loaded since
                // the last question.
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Scan(assembly);
                }

                return _closedBaseTypes.Contains(type)
                    || (type.IsGenericType
                        && _genericSubclasses.TryGetValue(type.GetGenericTypeDefinition(), out var subclasses)
                        && subclasses.Any(x => CanDeriveFrom(x, type)));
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

        private static bool CanDeriveFrom(Type subclass, Type type)
        {
            var arguments = new Type?[subclass.GetGenericArguments().Length];
            if (subclass.BaseType is not { } baseType || !Matches(baseType, type, arguments))
            {
                return false;
            }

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
