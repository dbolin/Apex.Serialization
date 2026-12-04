using System;
using System.IO;

namespace Apex.Serialization
{
    public interface IBinary : IDisposable
    {
        /// <summary>
        /// Interns <paramref name="o"/>: a write refers to it by its position among the interned objects in place
        /// of writing it, and a read returns the object interned at that position.  Graph mode only.  A write
        /// finds it with <see cref="object.Equals(object)"/> and <see cref="object.GetHashCode"/>, so an object
        /// that is equal to an interned one is written as the interned one.  Interning an object that is already
        /// interned, or equal to an interned one, does nothing: the first one interned keeps the position, and no
        /// position is taken for the second.  A string in a field or array element
        /// declared <see cref="string"/> is never looked up, so interning a string doesn't change how it is
        /// written there.  A boxed value, a delegate and a <see cref="Type"/> are never looked up anywhere, so
        /// interning one doesn't change how it is written.  The serializer keeps an interned object's lookup
        /// entry from one stream to the next, so the object's hash code and equality must not change after it is
        /// interned.
        /// </summary>
        void Intern(object o);

        /// <summary>
        /// Generates the serialization code for <paramref name="type"/> ahead of its first write/read: the
        /// delegates used when type information accompanies the value, plus the leaner variants used when
        /// the value is exactly its declared type (a sealed class, a value type, or an instance of exactly
        /// a class that's neither sealed nor abstract, other than <see cref="object"/>).  Building them also compiles, best-effort, the base-class-chain code the type's writers
        /// and readers depend on (not applicable when the settings flatten class hierarchies).  Results are
        /// cached process-wide per settings, so one call covers every serializer instance built from the
        /// same settings; repeated calls are cheap cache hits.
        /// </summary>
        void Precompile(Type type);

        /// <summary>
        /// Generates the write/read delegates used when <typeparamref name="T"/> is written or read
        /// directly, or as a field whose declared type is <typeparamref name="T"/>, and the value is
        /// exactly <typeparamref name="T"/> (a sealed class, a value type, or an instance of exactly a class
        /// that's neither sealed nor abstract, other than <see cref="object"/>).  Prefer
        /// <see cref="Precompile(Type)"/> for whole-type warm-up; it includes this when applicable.
        /// Results are cached process-wide per settings.
        /// </summary>
        void Precompile<T>();
        T Read<T>(Stream inputStream);
        void Write<T>(T value, Stream outputStream);

        void SetCustomHookContext<T>(T context)
            where T : class;

        /// <summary>
        /// Registers the instance that every occurrence of a boundary type will resolve to on the next
        /// Read.  There is one substitute per marked type, so all occurrences of it in a payload alias
        /// that instance.  Substitutes are cleared after each Read, so they must be registered per read
        /// operation.  Only supported for Graph serialization.
        /// <para>
        /// This method verifies only that the substitute is assignable to the marked type.  It must also
        /// be assignable to every concrete type the payload holds under that marked type, which cannot be
        /// checked until the payload is read; a mismatch throws an InvalidOperationException naming the
        /// types involved during the Read.  A payload containing two sibling subclasses of one marked
        /// base therefore cannot be satisfied, since no single instance is assignable to both.
        /// </para>
        /// </summary>
        /// <param name="type">The marked boundary type, or any subclass of one.</param>
        /// <param name="substitute">The instance to resolve occurrences of that type to.</param>
        void SetBoundarySubstitute(Type type, object substitute);

        /// <summary>
        /// Registers the instance that every occurrence of a boundary type will resolve to on the next
        /// Read.  There is one substitute per marked type, so all occurrences of it in a payload alias
        /// that instance.  Substitutes are cleared after each Read, so they must be registered per read
        /// operation.  Only supported for Graph serialization.
        /// <para>
        /// This method verifies only that the substitute is assignable to the marked type.  It must also
        /// be assignable to every concrete type the payload holds under that marked type, which cannot be
        /// checked until the payload is read; a mismatch throws an InvalidOperationException naming the
        /// types involved during the Read.  A payload containing two sibling subclasses of one marked
        /// base therefore cannot be satisfied, since no single instance is assignable to both.
        /// </para>
        /// </summary>
        /// <typeparam name="T">The marked boundary type, or any subclass of one.  Resolved through the
        /// class hierarchy, so registering with a subclass-typed variable still keys the marked base.</typeparam>
        /// <param name="substitute">The instance to resolve occurrences of that type to.</param>
        void SetBoundarySubstitute<T>(T substitute)
            where T : class;
    }
}