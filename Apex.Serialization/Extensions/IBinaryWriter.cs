using System;

namespace Apex.Serialization.Extensions
{
    public interface IBinaryWriter
    {
        void Write(string input);
        void Write<T>(T value) where T : struct;

        void WriteObject<T>(T value);

        /// <summary>
        /// Writes the memory of <paramref name="values"/> and no length, so the reader has to learn the count some other
        /// way before it calls <see cref="IBinaryReader.ReadValues{T}"/> with a span of that length.  The bytes are the
        /// ones an array of the values writes after its length when it is written as one copy of its memory: padding
        /// between fields is written as zeros, and a struct with a declared size (<c>StructLayout.Size</c>) as it lies.
        /// No custom serializer runs for <typeparamref name="T"/> or for a value inside it.
        /// </summary>
        void WriteValues<T>(ReadOnlySpan<T> values) where T : unmanaged
        {
            foreach (ref readonly var value in values)
            {
                Write(value);
            }
        }

        /// <summary>
        /// Writes <paramref name="bytes"/> as they are and no length, to be read back with
        /// <see cref="IBinaryReader.ReadBytes"/> into a span of the same length.
        /// </summary>
        void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            WriteValues(bytes);
        }
    }
}
