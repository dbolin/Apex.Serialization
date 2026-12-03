using Apex.Serialization.Extensions;
using Apex.Serialization.Internal.Reflection;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using static Apex.Serialization.Binary;

namespace Apex.Serialization
{
    public enum Mode
    {
        Tree = 0,
        Graph = 1
    }

    public sealed class Settings
    {
        public Mode SerializationMode { get; set; }

        public bool AllowFunctionSerialization { get; set; }

        public bool SupportSerializationHooks { get; set; }

        public int InliningMaxDepth { get; set; } = 10;

        public bool UseSerializedVersionId { get; set; } = true;

        public bool FlattenClassHierarchy { get; set; } = true;

        internal bool ForceReflectionToSetReadonlyFields { get; set; }

        private readonly Dictionary<Type, CustomSerializerDelegate> CustomActionSerializers = new Dictionary<Type, CustomSerializerDelegate>();
        private readonly Dictionary<Type, CustomSerializerDelegate> CustomActionDeserializers = new Dictionary<Type, CustomSerializerDelegate>();
        private readonly Dictionary<Type, CustomSerializerDelegate> CustomActionInstantiators = new Dictionary<Type, CustomSerializerDelegate>();

        private readonly HashSet<Type> WhitelistedTypes = new HashSet<Type>();
        private readonly List<Func<Type, bool>> WhitelistFuncs = new List<Func<Type, bool>>();

        private readonly HashSet<Type> BoundaryTypes = new HashSet<Type>();

        private HashSet<Assembly>? DelegateMethodAssemblies;

        private static readonly HashSet<Type> _ineligibleBoundaryBaseTypes = new HashSet<Type>
        {
            typeof(object),
            typeof(ValueType),
            typeof(Enum),
            typeof(Array),
        };

        /// <summary>
        /// Registers a custom serializer action.
        /// </summary>
        /// <typeparam name="T">Type to which the custom serialization will apply, including a value type that would otherwise be written as one copy of its memory.  Does not apply to bool, char, byte, sbyte, short, ushort, int, uint, long, ulong, float, double, decimal, IntPtr, UIntPtr, Guid, enums, strings, delegates or Type objects.</typeparam>
        /// <param name="writeMethod">Method to be called when a type matching T is to be serialized.</param>
        /// <param name="readMethod">Method to be called when a type matching T is to be deserialized.  A value type arrives as a copy, so register a custom instantiator to produce it.</param>
        public Settings RegisterCustomSerializer<T>(Action<T, IBinaryWriter> writeMethod, Action<T, IBinaryReader> readMethod)
        {
            CustomActionSerializers.Add(typeof(T), new CustomSerializerDelegate(
                writeMethod,
                null
                ));
            CustomActionDeserializers.Add(typeof(T), new CustomSerializerDelegate(
                readMethod,
                null));
            return this;
        }

        /// <summary>
        /// Registers a custom serializer action that applies to an open generic type.
        /// </summary>
        /// <param name="type">The open generic type to be directed to the custom serialization functions.</param>
        /// <param name="serializerClass">The type of the class which declares the serialization functions. The methods must static.</param>
        /// <param name="writeMethod">The name of the generic method to be used to write the objects.</param>
        /// <param name="readMethod">The name of the generic method to be used to read the objects.  A value type arrives as a copy, so register a custom instantiator to produce it.</param>
        /// <param name="customContextType">The type of the custom context, if any.</param>
        /// <returns></returns>
        /// <exception cref="ArgumentException"></exception>
        public Settings RegisterCustomSerializer(Type type, Type serializerClass, string writeMethod, string readMethod, Type? customContextType = null)
        {
            var expectedLength = customContextType != null ? 3 : 2;

            var writeMethodInfo = serializerClass.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .SingleOrDefault(x => x.Name == writeMethod
                && x.IsGenericMethodDefinition && x.GetParameters().Length == expectedLength
                && (expectedLength == 2 || x.GetParameters()[2].ParameterType == customContextType)
                && x.GetParameters()[1].ParameterType == typeof(IBinaryWriter)
                && x.GetParameters()[0].ParameterType == type.MakeGenericType(x.GetGenericArguments()));

            if (writeMethodInfo == null)
            {
                throw new ArgumentException($"Unable to find method '{writeMethod}' on type '{serializerClass.Name}' with appropriate parameter types");
            }

            var readMethodInfo = serializerClass.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .SingleOrDefault(x => x.Name == readMethod
                && x.IsGenericMethodDefinition && x.GetParameters().Length == expectedLength
                && (expectedLength == 2 || x.GetParameters()[2].ParameterType == customContextType)
                && x.GetParameters()[1].ParameterType == typeof(IBinaryReader)
                && x.GetParameters()[0].ParameterType == type.MakeGenericType(x.GetGenericArguments()));

            if (readMethodInfo == null)
            {
                throw new ArgumentException($"Unable to find method '{readMethod}' on type '{serializerClass.Name}' with appropriate parameter types");
            }

            CustomActionSerializers.Add(type, new CustomSerializerDelegate(writeMethodInfo, customContextType));
            CustomActionDeserializers.Add(type, new CustomSerializerDelegate(readMethodInfo, customContextType));
            return this;
        }

        /// <summary>
        /// Registers a custom serializer action.
        /// </summary>
        /// <typeparam name="T">Type to which the custom serialization will apply, including a value type that would otherwise be written as one copy of its memory.  Does not apply to bool, char, byte, sbyte, short, ushort, int, uint, long, ulong, float, double, decimal, IntPtr, UIntPtr, Guid, enums, strings, delegates or Type objects.</typeparam>
        /// <typeparam name="TContext">Type of custom serialization context.  Will be null if the current context is not set or cannot be cast to this type.</typeparam>
        /// <param name="writeMethod">Method to be called when a type matching T is to be serialized.</param>
        /// <param name="readMethod">Method to be called when a type matching T is to be deserialized.  A value type arrives as a copy, so register a custom instantiator to produce it.</param>
        public Settings RegisterCustomSerializer<T, TContext>(Action<T, IBinaryWriter, TContext> writeMethod, Action<T, IBinaryReader, TContext> readMethod)
            where TContext : class
        {
            CustomActionSerializers.Add(typeof(T), new CustomSerializerDelegate(
                writeMethod,
                typeof(TContext)
                ));
            CustomActionDeserializers.Add(typeof(T), new CustomSerializerDelegate(
                readMethod,
                typeof(TContext)
                ));
            return this;
        }

        /// <summary>
        /// Registers a custom function to instantiate objects prior to deserialization. When it instantiates a class in graph mode, reading a non-value type within this function throws an InvalidOperationException, as this could corrupt the object graph (a value type's instantiator may read objects, unless it's read from inside a class's instantiator).
        /// </summary>
        /// <typeparam name="T">Type to which the custom instantiation will apply.  Does not apply to bool, char, byte, sbyte, short, ushort, int, uint, long, ulong, float, double, decimal, IntPtr, UIntPtr, Guid, enums, strings, delegates or Type objects, and any other value type uses it only when a custom serializer is registered for it too.</typeparam>
        /// <param name="instantiationFunc">Method to be called when a type matching T is to be instantiated.</param>
        /// <returns></returns>
        public Settings RegisterCustomInstantiator<T>(Func<IBinaryReader, T> instantiationFunc)
        {
            CustomActionInstantiators.Add(typeof(T), new CustomSerializerDelegate(instantiationFunc, null));
            return this;
        }

        /// <summary>
        /// Registers a custom function to instantiate objects prior to deserialization. When it instantiates a class in graph mode, reading a non-value type within this function throws an InvalidOperationException, as this could corrupt the object graph (a value type's instantiator may read objects, unless it's read from inside a class's instantiator).
        /// </summary>
        /// <param name="type">The open generic type to be directed to the custom instantiation function.  A value type uses it only when a custom serializer is registered for it too.</param>
        /// <param name="serializerClass">The type of the class which declares the instantiation function. The methods must static.</param>
        /// <param name="methodName">The name of the generic method to be used to instantiate the objects.</param>
        /// <param name="customContextType">The type of the custom context, if any.</param>
        /// <returns></returns>
        /// <exception cref="ArgumentException"></exception>
        public Settings RegisterCustomInstantiator(Type type, Type serializerClass, string methodName, Type? customContextType = null)
        {
            var methodInfo = serializerClass.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .SingleOrDefault(x => x.Name == methodName
                && x.IsGenericMethodDefinition && x.GetParameters().Length == 1
                && x.GetParameters()[0].ParameterType == typeof(IBinaryReader)
                && x.ReturnType == type.MakeGenericType(x.GetGenericArguments()));

            if (methodInfo == null)
            {
                throw new ArgumentException($"Unable to find method '{methodName}' on type '{serializerClass.Name}' with appropriate parameter types");
            }

            CustomActionInstantiators.Add(type, new CustomSerializerDelegate(methodInfo, customContextType));
            return this;
        }

        /// <summary>
        /// Marks a type as able to be serialized.
        /// </summary>
        /// <param name="type">The type to mark as serializable</param>
        public Settings MarkSerializable(Type type)
        {
            WhitelistedTypes.Add(type);
            if (!FlattenClassHierarchy && type.BaseType != null)
            {
                MarkSerializable(type.BaseType);
            }
            return this;
        }

        /// <summary>
        /// Marks types as serializable according to a predicate.
        /// </summary>
        /// <param name="type">The predicate function to determine whether a type can be serialized</param>
        public Settings MarkSerializable(Func<Type, bool> isTypeSerializable)
        {
            WhitelistFuncs.Add(isTypeSerializable);
            return this;
        }

        /// <summary>
        /// Marks a type as a serialization boundary.  Instances of a boundary type are written as a
        /// reference/type header with no field payload, so the graph is never traversed through them,
        /// and each occurrence is resolved on read to a substitute supplied via
        /// IBinary.SetBoundarySubstitute.  Only supported for Graph serialization.
        /// </summary>
        /// <typeparam name="T">The type to treat as a boundary.  Subclasses are boundaries as well.</typeparam>
        public Settings MarkBoundary<T>()
            where T : class
        {
            return MarkBoundary(typeof(T));
        }

        /// <summary>
        /// Marks a type as a serialization boundary.  Instances of a boundary type are written as a
        /// reference/type header with no field payload, so the graph is never traversed through them,
        /// and each occurrence is resolved on read to a substitute supplied via
        /// IBinary.SetBoundarySubstitute.  Only supported for Graph serialization.
        /// </summary>
        /// <param name="type">The type to treat as a boundary.  Subclasses are boundaries as well.</param>
        public Settings MarkBoundary(Type type)
        {
            if (type.IsValueType || type.IsPointer || type.IsByRef)
            {
                throw new ArgumentException($"Type '{type.FullName}' cannot be a serialization boundary because it is not a reference type", nameof(type));
            }

            if (type.IsArray || type == typeof(string)
                || typeof(Delegate).IsAssignableFrom(type)
                || typeof(Type).IsAssignableFrom(type))
            {
                throw new ArgumentException($"Type '{type.FullName}' cannot be a serialization boundary because strings, arrays, delegates and Types are serialized without traversing fields", nameof(type));
            }

            // Boundary matching walks the base chain, so a marked interface could never match anything.
            if (type.IsInterface)
            {
                throw new ArgumentException($"Type '{type.FullName}' cannot be a serialization boundary because boundaries are matched by class hierarchy; mark the implementing class instead", nameof(type));
            }

            // These are reference types that pass every per-type check above, but sit at the root of the
            // class hierarchy or of a whole category. Boundary matching walks the base chain, so marking
            // one would make unrelated types - including the categories rejected above - boundaries.
            // Delegate and MulticastDelegate need no entry here; the Delegate check above covers them.
            if (_ineligibleBoundaryBaseTypes.Contains(type))
            {
                throw new ArgumentException($"Type '{type.FullName}' cannot be a serialization boundary because unrelated types derive from it, which would make them boundaries as well", nameof(type));
            }

            // IsBoundaryType compares against constructed types, so a marked open generic definition
            // would never match and the call would silently do nothing.
            if (type.IsGenericTypeDefinition)
            {
                throw new ArgumentException($"Type '{type.FullName}' cannot be a serialization boundary because it is an open generic type definition; mark a constructed type instead", nameof(type));
            }

            BoundaryTypes.Add(type);
            return this;
        }

        /// <summary>
        /// Limits the methods a deserialized delegate may call to those declared in <paramref name="assemblies"/>, and a
        /// generic method to type arguments from them; reading a delegate to any other method throws
        /// <see cref="InvalidDataException"/>, and writing one throws <see cref="InvalidOperationException"/>, so data
        /// these settings couldn't read is refused when it's written.  Until this is called a delegate may call any
        /// method.  Each call adds to the assemblies allowed.
        /// </summary>
        public Settings AllowDelegateMethodsFrom(params Assembly[] assemblies)
        {
            DelegateMethodAssemblies ??= new HashSet<Assembly>();
            DelegateMethodAssemblies.UnionWith(assemblies);
            return this;
        }

        private static readonly Dictionary<ImmutableSettings, ImmutableSettings> _constructedSettings
            = new Dictionary<ImmutableSettings, ImmutableSettings>(new ImmutableSettingsDeduplicator());
        private static readonly object _constructedSettingsLock = new object();

        internal ImmutableSettings ToImmutable()
        {
            // Rejected here rather than only during code generation so the error surfaces regardless of
            // which direction is generated first, and for Precompile, which generates both.
            if (BoundaryTypes.Count > 0 && SerializationMode != Mode.Graph)
            {
                throw new InvalidOperationException("Serialization boundaries are only supported for Graph serialization");
            }

            var result = new ImmutableSettings(
                SerializationMode,
                AllowFunctionSerialization,
                SupportSerializationHooks,
                InliningMaxDepth,
                UseSerializedVersionId,
                FlattenClassHierarchy,
                ForceReflectionToSetReadonlyFields,
                CustomActionSerializers,
                CustomActionDeserializers,
                CustomActionInstantiators,
                WhitelistedTypes,
                WhitelistFuncs,
                BoundaryTypes,
                DelegateMethodAssemblies);
            lock (_constructedSettingsLock)
            {
                if(_constructedSettings.TryGetValue(result, out var previousConstructed))
                {
                    return previousConstructed;
                }
                _constructedSettings.Add(result, result);
            }

            return result;
        }
    }

    internal sealed class ImmutableSettings : IEquatable<ImmutableSettings>
    {
        public Mode SerializationMode { get; }
        public bool AllowFunctionSerialization { get; }
        public bool SupportSerializationHooks { get; }
        public bool UseSerializedVersionId { get; }
        public bool FlattenClassHierarchy { get; }
        public Dictionary<Type, CustomSerializerDelegate> CustomActionSerializers { get; }
        public Dictionary<Type, CustomSerializerDelegate> CustomActionDeserializers { get; }
        public Dictionary<Type, CustomSerializerDelegate> CustomActionInstantiators { get; }
        public HashSet<Type> WhitelistedTypes { get; }
        public List<Func<Type, bool>> WhitelistFuncs { get; }
        public HashSet<Type> BoundaryTypes { get; }
        public HashSet<Assembly>? DelegateMethodAssemblies { get; }
        public bool UseConstructors { get; } = true;
        public int InliningMaxDepth { get; }

        internal bool ForceReflectionToSetReadonlyFields { get; }

        internal bool HasCustomValueTypeSerializers { get; }

        private readonly ConcurrentDictionary<Type, bool> _containsCustomSerializedValue = new ConcurrentDictionary<Type, bool>();

        internal static bool MatchesRegistration(Type registeredType, Type type, out bool throughGenericDefinition)
        {
            throughGenericDefinition = type.IsConstructedGenericType && registeredType == type.GetGenericTypeDefinition();
            return throughGenericDefinition || registeredType == type;
        }

        internal bool HasCustomSerializers => SupportSerializationHooks && CustomActionSerializers.Count != 0;

        internal bool HasCustomSerializer(Type type)
        {
            return SupportSerializationHooks && CustomActionSerializers.Keys.Any(x => MatchesRegistration(x, type, out _));
        }

        internal bool IsCustomSerializedValue(Type type)
        {
            return HasCustomValueTypeSerializers
                && type.IsValueType
                && !TypeFields.IsNeverCustomSerialized(type)
                && CustomActionSerializers.Keys.Any(x => MatchesRegistration(x, type, out _));
        }

        internal bool ContainsCustomSerializedValue(Type type)
        {
            return HasCustomValueTypeSerializers
                && type.IsValueType
                && !TypeFields.IsNeverCustomSerialized(type)
                && _containsCustomSerializedValue.GetOrAdd(type, FindCustomSerializedValue);
        }

        private bool FindCustomSerializedValue(Type type)
        {
            return IsCustomSerializedValue(type)
                || (TypeFields.HasPrimitiveShape(type) && TypeFields.GetFields(type).Any(x => ContainsCustomSerializedValue(x.FieldType)));
        }

        private static HashSet<Type> _autoWhitelistedTypes = new HashSet<Type>
        {
            typeof(string),
            typeof(object),
            typeof(KeyValuePair<,>),
            typeof(Tuple<>),
            typeof(Tuple<,>),
            typeof(Tuple<,,>),
            typeof(Tuple<,,,>),
            typeof(Tuple<,,,,>),
            typeof(Tuple<,,,,,>),
            typeof(Tuple<,,,,,,>),
            typeof(Tuple<,,,,,,,>),
            typeof(ValueTuple<>),
            typeof(ValueTuple<,>),
            typeof(ValueTuple<,,>),
            typeof(ValueTuple<,,,>),
            typeof(ValueTuple<,,,,>),
            typeof(ValueTuple<,,,,,>),
            typeof(ValueTuple<,,,,,,>),
            typeof(ValueTuple<,,,,,,,>),
        };

        internal bool IsTypeSerializable(Type type)
        {
            if (type.IsGenericType && !type.IsGenericTypeDefinition)
            {
                type = type.GetGenericTypeDefinition();
                if (_autoWhitelistedTypes.Contains(type))
                {
                    return true;
                }
            }

            if (type == typeof(FieldInfoModifier.TestReadonly))
            {
                return true;
            }

            if (type.IsArray)
            {
                return true;
            }

            if (typeof(Delegate).IsAssignableFrom(type))
            {
                return true;
            }

            if (typeof(Type).IsAssignableFrom(type))
            {
                return true;
            }

            if (type.GetCustomAttribute(typeof(CompilerGeneratedAttribute)) != null)
            {
                return true;
            }

            if (TypeFields.HoldsOnlyPrimitives(type))
            {
                return true;
            }

            if (IsSpecialCoreType(type))
            {
                return true;
            }

            if (_autoWhitelistedTypes.Contains(type))
            {
                return true;
            }

            var declaringTypeIsSerializeable = type.DeclaringType != null && IsTypeSerializable(type.DeclaringType);

            return declaringTypeIsSerializeable
                || WhitelistedTypes.Contains(type)
                || WhitelistFuncs.Any(x => x(type));
        }

        internal bool AllowsDelegateMethod(Type declaringType, Type[]? genericArguments)
        {
            return DelegateMethodAssemblies == null
                || (DelegateMethodAssemblies.Contains(declaringType.Assembly)
                    && (genericArguments == null || genericArguments.All(IsFromDelegateMethodAssemblies)));
        }

        private bool IsFromDelegateMethodAssemblies(Type type)
        {
            if (type.HasElementType)
            {
                return IsFromDelegateMethodAssemblies(type.GetElementType()!);
            }

            return DelegateMethodAssemblies!.Contains(type.Assembly)
                && (!type.IsGenericType || type.GetGenericArguments().All(IsFromDelegateMethodAssemblies));
        }

        private readonly ConcurrentDictionary<Type, Type?> _boundaryTypeCache = new ConcurrentDictionary<Type, Type?>();

        /// <summary>
        /// Returns the marked boundary type that <paramref name="type"/> resolves to - itself or the
        /// nearest marked base type - or null if it is not a boundary type.  The returned type is the
        /// key a substitute must be registered under.
        /// </summary>
        internal Type? IsBoundaryType(Type type)
        {
            if (BoundaryTypes.Count == 0)
            {
                return null;
            }

            return _boundaryTypeCache.GetOrAdd(type, t =>
            {
                for (var current = t; current != null; current = current.BaseType)
                {
                    if (BoundaryTypes.Contains(current))
                    {
                        return current;
                    }
                }

                return null;
            });
        }

        private bool IsSpecialCoreType(Type type)
        {
            if (
                (
                    type.Assembly == typeof(List<>).Assembly
                    || type.Assembly == typeof(Queue<>).Assembly
                    || type.Assembly == typeof(ImmutableList<>).Assembly
                )
                &&
                (type.Namespace == "System.Collections.Generic"
                || type.Namespace == "System.Collections.Immutable")
                && (!type.IsPublic))
            {
                return true;
            }

            if (type.BaseType != null
                && type.BaseType.IsGenericType
                && type.BaseType.GetGenericTypeDefinition() == typeof(EqualityComparer<>)
                && typeof(EqualityComparer<>).Assembly == type.Assembly)
            {
                return true;
            }

            if (type.BaseType != null
                && type.BaseType.IsGenericType
                && type.BaseType.GetGenericTypeDefinition() == typeof(Comparer<>)
                && typeof(Comparer<>).Assembly == type.Assembly)
            {
                return true;
            }

            if ((type.Namespace == "System.Collections.Generic"
                || type.Namespace == "System.Collections.Immutable")
                && type.BaseType != null
                && IsTypeSerializable(type.BaseType))
            {
                return true;
            }

            if (type == typeof(SerializationInfo))
            {
                return true;
            }

            return false;
        }


        private readonly int _hashCode;

        internal ImmutableSettings(Mode serializationMode,
            bool allowFunctionSerialization,
            bool supportSerializationHooks,
            int inliningMaxDepth,
            bool useSerializedVersionId,
            bool flattenClassHierarchy,
            bool forceReflectionToSetReadonlyFields,
            Dictionary<Type, CustomSerializerDelegate> customActionSerializers,
            Dictionary<Type, CustomSerializerDelegate> customActionDeserializers,
            Dictionary<Type, CustomSerializerDelegate> customActionInstatiators,
            HashSet<Type> whitelistedTypes,
            List<Func<Type, bool>> whitelistFuncs,
            HashSet<Type> boundaryTypes,
            HashSet<Assembly>? delegateMethodAssemblies)
        {
            SerializationMode = serializationMode;
            AllowFunctionSerialization = allowFunctionSerialization;
            SupportSerializationHooks = supportSerializationHooks;
            UseSerializedVersionId = useSerializedVersionId;
            FlattenClassHierarchy = flattenClassHierarchy;
            ForceReflectionToSetReadonlyFields = forceReflectionToSetReadonlyFields;
            InliningMaxDepth = inliningMaxDepth;

            CustomActionSerializers = new Dictionary<Type, CustomSerializerDelegate>(customActionSerializers);
            CustomActionDeserializers = new Dictionary<Type, CustomSerializerDelegate>(customActionDeserializers);
            CustomActionInstantiators = new Dictionary<Type, CustomSerializerDelegate>(customActionInstatiators);
            HasCustomValueTypeSerializers = SupportSerializationHooks
                && CustomActionSerializers.Keys.Any(x => x.IsValueType && !TypeFields.IsNeverCustomSerialized(x));
            WhitelistedTypes = new HashSet<Type>(whitelistedTypes);
            WhitelistFuncs = new List<Func<Type, bool>>(whitelistFuncs);
            BoundaryTypes = new HashSet<Type>(boundaryTypes);
            DelegateMethodAssemblies = delegateMethodAssemblies == null ? null : new HashSet<Assembly>(delegateMethodAssemblies);

            _hashCode = HashCode.Combine(
                HashCode.Combine(SerializationMode,
                    AllowFunctionSerialization,
                    SupportSerializationHooks,
                    UseConstructors,
                    InliningMaxDepth,
                    UseSerializedVersionId,
                    FlattenClassHierarchy,
                    ForceReflectionToSetReadonlyFields),
                HashCode.Combine(CustomActionSerializers.Select(x => HashCode.Combine(x.Key, x.Value.GetHashCode())).Aggregate(0, (a,b) => HashCode.Combine(a,b))),
                HashCode.Combine(CustomActionDeserializers.Select(x => HashCode.Combine(x.Key, x.Value.GetHashCode())).Aggregate(0, (a, b) => HashCode.Combine(a, b))),
                HashCode.Combine(WhitelistedTypes.Select(x => x.GetHashCode()).Aggregate(0, (a, b) => HashCode.Combine(a, b))),
                HashCode.Combine(WhitelistFuncs.Select(x => x.GetHashCode()).Aggregate(0, (a, b) => HashCode.Combine(a, b))),
                // Order-insensitive so this agrees with ImmutableSettingsDeduplicator's SetEquals on
                // BoundaryTypes.  Both must include BoundaryTypes or boundary settings dedup onto
                // non-boundary settings and share their generated write/read methods.
                HashCode.Combine(BoundaryTypes.Aggregate(0, (a, x) => a ^ x.GetHashCode())),
                DelegateMethodAssemblies?.Aggregate(1, (a, x) => a ^ x.GetHashCode()) ?? 0
                );
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as ImmutableSettings);
        }

        public bool Equals([AllowNull] ImmutableSettings other)
        {
            return ReferenceEquals(this, other);
        }

        public override int GetHashCode()
        {
            return _hashCode;
        }

        internal static readonly Dictionary<ImmutableSettings, Type> _generatedTypes = new Dictionary<ImmutableSettings, Type>();
        private static readonly object _generatedTypesLock = new object();

        internal Type GetGeneratedType()
        {
            lock(_generatedTypesLock)
            {
                if(!_generatedTypes.TryGetValue(this, out var result))
                {
                    result = CreateGeneratedType();
                    _generatedTypes.Add(this, result);
                }
                return result;
            }
        }

        private Type CreateGeneratedType()
        {
            var assemblyName = new AssemblyName("Apex.Serialization.Anonymous.Settings");
            var assemblyBuilder = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.RunAndCollect);
            var moduleBuilder = assemblyBuilder.DefineDynamicModule("Main");
            var tb = moduleBuilder.DefineType(
                $"Settings_{_hashCode}_{Guid.NewGuid()}",
                TypeAttributes.NotPublic
                | TypeAttributes.Class
                | TypeAttributes.Sealed
                );
            return tb.CreateType() ?? throw new InvalidOperationException("Failed to dynamically generate settings type");
        }
    }
}
