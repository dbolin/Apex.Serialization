using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Apex.Serialization.Internal.Reflection
{
    internal static class StaticTypeInfo<T>
    {
        internal static bool IsSealedOrHasNoDescendents = typeof(T).IsSealed || StaticTypeInfo.HasNoDescendents(typeof(T));
        internal static bool IsValueType = typeof(T).IsValueType;
        internal static bool IsNullable = typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(Nullable<>);
    }

    internal static class StaticTypeInfo
    {
        private static ConcurrentDictionary<Type, bool> _isSealedOrHasNoDescendantsMap = new ConcurrentDictionary<Type, bool>();

        internal static bool IsSealedOrHasNoDescendents(Type t) => t.IsSealed || HasNoDescendents(t);
        internal static bool HasNoDescendents(Type t)
        {
            if (t.IsInterface || t.IsAbstract || typeof(Delegate).IsAssignableFrom(t))
            {
                return false;
            }

            return _isSealedOrHasNoDescendantsMap.GetOrAdd(t, k =>
            {
                if(t == typeof(object))
                {
                    return false;
                }

                return !GetTypesWithDescendents().Contains(t);
            }
            );
        }

        private static HashSet<Type>? _allTypes;
        private static HashSet<Type>? _typesWithDescendents;
        private static object _allAssembliesLock = new object();

        private static HashSet<Type> AllTypes()
        {
            if (_allTypes != null)
            {
                return _allTypes;
            }

            lock (_allAssembliesLock)
            {
                var entry = Assembly.GetEntryAssembly();
                var allAssemblies = new HashSet<Assembly>();
                Add(allAssemblies, entry);

                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    allAssemblies.Add(assembly);
                }

                _allTypes = GetAllTypesFrom(allAssemblies);
                return _allTypes;
            }
        }

        private static HashSet<Type> GetTypesWithDescendents()
        {
            if(_typesWithDescendents != null)
            {
                return _typesWithDescendents;
            }

            lock(_allAssembliesLock)
            {
                _typesWithDescendents = GetAllTypesWithDescendents(AllTypes());
                return _typesWithDescendents;
            }
        }

        private static HashSet<Type> GetAllTypesWithDescendents(HashSet<Type> allTypes)
        {
            var result = new HashSet<Type>();
            foreach(var type in allTypes)
            {
                if(type.BaseType != null)
                {
                    result.Add(type.BaseType);
                }
            }

            return result;
        }

        private static HashSet<Type> GetAllTypesFrom(HashSet<Assembly> allAssemblies)
        {
            var result = new HashSet<Type>();
            foreach (var assembly in allAssemblies)
            {
                try
                {
                    foreach (var type in assembly.DefinedTypes)
                    {
                        if(type.BaseType == typeof(object))
                        {
                            continue;
                        }

                        result.Add(type);
                    }
                }
                catch (ReflectionTypeLoadException e)
                {
                    if(e.Types != null)
                    {
                        foreach(var type in e.Types)
                        {
                            if(type == null)
                            {
                                continue;
                            }

                            if (type.BaseType == typeof(object))
                            {
                                continue;
                            }

                            result.Add(type);
                        }
                    }
                }
            }

            return result;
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
        /// constructor only after reading everything the object holds, and a reference back to the object that isn't
        /// built yet reads as null.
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
                // should never happen, but return false since this is unknown behavior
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
