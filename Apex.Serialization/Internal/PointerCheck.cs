using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Apex.Serialization.Internal
{
    /// <summary>
    /// A run of values is written as a copy of its memory, so a pointer or function pointer in it would be saved as an
    /// address, which differs between hosts and means nothing to the reader.  A native-sized integer is not refused:
    /// it is written as the integer it is, as in an array.
    /// </summary>
    internal static class PointerCheck
    {
        internal static bool HoldsPointer(Type type)
        {
            if (type.IsPointer || type.IsFunctionPointer)
            {
                return true;
            }

            if (!type.IsValueType || type.IsPrimitive || type.IsEnum)
            {
                return false;
            }

            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (HoldsPointer(field.FieldType))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal static class PointerCheck<T> where T : unmanaged
    {
        private static readonly bool HoldsPointer = PointerCheck.HoldsPointer(typeof(T));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void ThrowIfHoldsPointer()
        {
            if (HoldsPointer)
            {
                ThrowHelper.ThrowValuesHoldPointer(typeof(T));
            }
        }
    }
}
