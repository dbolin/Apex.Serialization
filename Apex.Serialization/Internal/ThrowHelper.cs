using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Apex.Serialization.Internal
{
    internal static class ThrowHelper
    {
        // The name comes from the stream and can be a megabyte long.
        private const int MaxNameInMessage = 512;

        [DoesNotReturn]
        internal static void ThrowObjectReferenceDuringInstantiation()
        {
            throw new InvalidOperationException("Unable to read an object reference in graph mode during custom instantiation");
        }

        [DoesNotReturn]
        internal static void ThrowVersionIdMismatch(Type type)
        {
            throw new InvalidOperationException($"SerializedVersionUniqueId does not match for Type {type.FullName}");
        }

        [DoesNotReturn]
        internal static void ThrowIndexOutOfRange()
        {
            throw new ArgumentOutOfRangeException("index");
        }

        [DoesNotReturn]
        internal static void ThrowEndOfStream()
        {
            throw new EndOfStreamException("The stream ended before the serialized data did");
        }

        [DoesNotReturn]
        internal static void ThrowInvalidLength(string what, long length)
        {
            throw new InvalidDataException($"The serialized data holds an invalid {what}: {length}");
        }

        [DoesNotReturn]
        internal static void ThrowInvalidReference(string what, int index)
        {
            throw new InvalidDataException($"The serialized data refers to {what} {index}, which hasn't been read");
        }

        [DoesNotReturn]
        internal static Delegate ThrowInvalidDelegate(string reason, Exception? cause = null)
        {
            throw new InvalidDataException($"The serialized data holds a delegate that can't be read: {reason}", cause);
        }

        [DoesNotReturn]
        internal static void ThrowDelegateToDynamicMethod(MethodInfo method)
        {
            throw new NotSupportedException($"Can't write a delegate to the dynamic method {method.Name}: it has no declaring type for the reader to find it in");
        }

        private const string HowSubclassesAreCounted =
            " The serializer decides that from the assemblies loaded when it first writes, reads or precompiles the class or a type that holds it, so load the assembly that defines the subclass before then."
            + " It also doesn't count a non-public generic subclass that passes its own type parameters to a generic core-library base class: make such a subclass public, or declare the member as an interface or an abstract class (or an array of one).";

        [DoesNotReturn]
        internal static void ThrowNotTheDeclaredType(Type declaredType, object value)
        {
            throw new InvalidOperationException(
                $"An object of type {value.GetType().FullName} can't be written where {declaredType.FullName} is declared, because {declaredType.FullName} is taken for a class nothing derives from."
                + HowSubclassesAreCounted);
        }

        [DoesNotReturn]
        internal static void ThrowNotTheDeclaredArrayType(Type declaredType, object value)
        {
            throw new InvalidOperationException(
                $"An array of type {value.GetType().FullName} can't be written where {declaredType.FullName} is declared, because the declared element type is taken for a class nothing derives from."
                + HowSubclassesAreCounted);
        }

        [DoesNotReturn]
        internal static void ThrowNotTheDeclaredArrayTypeInData(Type declaredType)
        {
            throw new InvalidDataException(
                $"The serialized data holds an array of another type where {declaredType.FullName} is declared, but the declared element type is taken for a class nothing derives from."
                + HowSubclassesAreCounted);
        }

        [DoesNotReturn]
        internal static void ThrowInvalidArrayFlag(byte flag, Type declaredType)
        {
            throw new InvalidDataException($"The serialized data marks an array declared as {declaredType.FullName} with {flag}, which the writer never writes");
        }

        [DoesNotReturn]
        internal static void ThrowNotAnArrayOfTheDeclaredType(Type type, Type declaredType)
        {
            throw new InvalidDataException($"The serialized data holds an object of type {type.FullName} where {declaredType.FullName} is declared, which it can't be held as");
        }

        [DoesNotReturn]
        internal static void ThrowImpossibleObjectType(Type type)
        {
            throw new InvalidDataException($"The serialized data holds an object of type {type.FullName}, which isn't a type an object can be read as");
        }

        [DoesNotReturn]
        internal static void ThrowDelegateMethodNotAllowed(MethodInfo method)
        {
            var declaringType = method.DeclaringType!;
            var typeArguments = method.IsGenericMethod
                ? $" over {string.Join(", ", method.GetGenericArguments().Select(x => $"{x.FullName ?? x.Name} ({x.Assembly.GetName().Name})"))}"
                : "";
            throw new InvalidOperationException($"Can't write a delegate to {declaringType.FullName}.{method.Name}{typeArguments}, declared in {declaringType.Assembly.GetName().Name}: "
                + "the settings don't allow delegate methods from that assembly, or generic methods over types from outside the allowed ones");
        }

        [DoesNotReturn]
        internal static void ThrowTooLargeToCheck(long elementCount)
        {
            throw new NotSupportedException($"An array of {elementCount} elements is too large to check against a stream that can't seek");
        }

        [DoesNotReturn]
        internal static void ThrowValuesHoldPointer(Type type)
        {
            throw new NotSupportedException($"Values of type {type.FullName} can't be written or read as a run: the type holds a pointer");
        }

        /// <summary>
        /// The exception the span constructor these checks replace throws for a position outside the buffer:
        /// <c>MalformedInputTests</c> counts one as a read that got past every check on the data, so a different type would
        /// hide that from it.
        /// </summary>
        [DoesNotReturn]
        internal static void ThrowOutsideBuffer()
        {
            throw new ArgumentOutOfRangeException(null, "A read or write went past the end of the stream buffer");
        }

        [DoesNotReturn]
        internal static void ThrowReservationTooLarge(int size)
        {
            throw new InvalidOperationException($"A single value of {size} bytes doesn't fit the {BufferedStream.MaxSize}-byte stream buffer");
        }

        [DoesNotReturn]
        internal static Type ThrowUnresolvableType(string name)
        {
            throw new InvalidOperationException($"Unable to resolve type: {(name.Length > MaxNameInMessage ? name.Substring(0, MaxNameInMessage) + "..." : name)}");
        }
    }
}
