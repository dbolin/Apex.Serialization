using Apex.Serialization.Internal;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Apex.Serialization.Extensions
{
    internal class BinaryWriter<TStream, TSettingGen> : IBinaryWriter
        where TStream : struct, IBinaryStream
    {
        public Binary<TStream, TSettingGen> _instance;

        public BinaryWriter(Binary<TStream, TSettingGen> instance)
        {
            _instance = instance;
        }

        public void Write(string input)
        {
            _instance._stream.Write(input);
        }

        public void Write<T>(T value) where T : struct 
        {
            _instance._stream.ReserveSize(Unsafe.SizeOf<T>());
            _instance._stream.Write(value);
        }

        public void WriteObject<T>(T value)
        {
            _instance.WriteObjectEntry(value);
        }

        public void WriteValues<T>(ReadOnlySpan<T> values) where T : unmanaged
        {
            PointerCheck<T>.ThrowIfHoldsPointer();
            _instance.WriteBlittable(ref MemoryMarshal.GetReference(values), values.Length);
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            _instance._stream.WriteValues<byte>(bytes);
        }
    }
}
