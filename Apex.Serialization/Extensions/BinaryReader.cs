using Apex.Serialization.Internal;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Apex.Serialization.Extensions
{
    internal class BinaryReader<TStream, TSettingGen> : IBinaryReader
        where TStream : struct, IBinaryStream
    {
        public Binary<TStream, TSettingGen> _instance;

        public BinaryReader(Binary<TStream, TSettingGen> instance)
        {
            _instance = instance;
        }

        public string? Read()
        {
            return _instance._stream.Read();
        }

        public T Read<T>() where T : struct
        {
            _instance._stream.ReserveSize(Unsafe.SizeOf<T>());
            return _instance._stream.Read<T>();
        }

        public T ReadObject<T>()
        {
            return _instance.ReadObjectEntry<T>();
        }

        public void ReadValues<T>(Span<T> values) where T : unmanaged
        {
            PointerCheck<T>.ThrowIfHoldsPointer();
            _instance.ReadBlittable(ref MemoryMarshal.GetReference(values), values.Length);
        }

        public void ReadBytes(Span<byte> bytes)
        {
            _instance._stream.ReadBytes(bytes);
        }
    }
}
