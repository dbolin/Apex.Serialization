using System;
using System.IO;
using System.Runtime.InteropServices;
using Apex.Serialization;
using Apex.Serialization.Extensions;
using BenchmarkDotNet.Attributes;

namespace Benchmark
{
    public unsafe class CustomSerializationNativeBlock
    {
        public struct Item
        {
            public long Id;
            public long Owner;
            public double X;
            public double Y;
            public double VelocityX;
            public double VelocityY;
            public int Kind;
            public int Flags;
            public float Health;
            public float Armor;
        }

        public sealed class NativeStore
        {
            public Item* Items;
            public int Count;

            public Span<Item> AsSpan() => new Span<Item>(Items, Count);
        }

        [Params(16_384, 131_072)]
        public int Count;

        private static Item* _loadBuffer;

        private NativeStore _store = new NativeStore();

        private readonly MemoryStream _saved = new MemoryStream();
        private readonly MemoryStream _block = new MemoryStream();
        private readonly MemoryStream _perItem = new MemoryStream();
        private readonly MemoryStream _managedArray = new MemoryStream();

        private readonly IBinary _blockBinary = Create(
            (store, writer) =>
            {
                writer.Write(store.Count);
                writer.WriteValues<Item>(store.AsSpan());
            },
            (store, reader) =>
            {
                store.Count = reader.Read<int>();
                store.Items = _loadBuffer;
                reader.ReadValues(store.AsSpan());
            });

        private readonly IBinary _perItemBinary = Create(
            (store, writer) =>
            {
                writer.Write(store.Count);
                for (var i = 0; i < store.Count; ++i)
                {
                    writer.Write(store.Items[i]);
                }
            },
            (store, reader) =>
            {
                store.Count = reader.Read<int>();
                store.Items = _loadBuffer;
                for (var i = 0; i < store.Count; ++i)
                {
                    store.Items[i] = reader.Read<Item>();
                }
            });

        private readonly IBinary _managedArrayBinary = Create(
            (store, writer) => writer.WriteObject(store.AsSpan().ToArray()),
            (store, reader) =>
            {
                var items = reader.ReadObject<Item[]>();
                store.Count = items.Length;
                store.Items = _loadBuffer;
                items.AsSpan().CopyTo(store.AsSpan());
            });

        [GlobalSetup(Targets = new[] { nameof(SaveBlock), nameof(SavePerItem), nameof(SaveManagedArray) })]
        public void SetupSave()
        {
            _store.Items = (Item*)NativeMemory.Alloc((UIntPtr)(uint)Count, (UIntPtr)(uint)sizeof(Item));
            _store.Count = Count;
            for (var i = 0; i < Count; ++i)
            {
                _store.Items[i] = new Item { Id = i, Owner = i / 7, X = i * 0.5, Y = -i, VelocityX = 1, VelocityY = 2, Kind = i % 5, Flags = i, Health = 100, Armor = 3 };
            }
        }

        [GlobalSetup(Target = nameof(LoadBlock))]
        public void SetupLoadBlock() => SetupLoad(_blockBinary, _block);

        [GlobalSetup(Target = nameof(LoadPerItem))]
        public void SetupLoadPerItem() => SetupLoad(_perItemBinary, _perItem);

        [GlobalSetup(Target = nameof(LoadManagedArray))]
        public void SetupLoadManagedArray() => SetupLoad(_managedArrayBinary, _managedArray);

        private void SetupLoad(IBinary binary, MemoryStream payload)
        {
            SetupSave();
            _loadBuffer = (Item*)NativeMemory.Alloc((UIntPtr)(uint)Count, (UIntPtr)(uint)sizeof(Item));
            binary.Write(_store, payload);
        }

        [Benchmark(Baseline = true)]
        public void SaveBlock()
        {
            _saved.Seek(0, SeekOrigin.Begin);
            _blockBinary.Write(_store, _saved);
        }

        [Benchmark]
        public void SavePerItem()
        {
            _saved.Seek(0, SeekOrigin.Begin);
            _perItemBinary.Write(_store, _saved);
        }

        [Benchmark]
        public void SaveManagedArray()
        {
            _saved.Seek(0, SeekOrigin.Begin);
            _managedArrayBinary.Write(_store, _saved);
        }

        [Benchmark]
        public long LoadBlock()
        {
            _block.Seek(0, SeekOrigin.Begin);
            return _blockBinary.Read<NativeStore>(_block).Items[Count - 1].Id;
        }

        [Benchmark]
        public long LoadPerItem()
        {
            _perItem.Seek(0, SeekOrigin.Begin);
            return _perItemBinary.Read<NativeStore>(_perItem).Items[Count - 1].Id;
        }

        [Benchmark]
        public long LoadManagedArray()
        {
            _managedArray.Seek(0, SeekOrigin.Begin);
            return _managedArrayBinary.Read<NativeStore>(_managedArray).Items[Count - 1].Id;
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            _blockBinary.Dispose();
            _perItemBinary.Dispose();
            _managedArrayBinary.Dispose();
            NativeMemory.Free(_store.Items);
            NativeMemory.Free(_loadBuffer);
            _loadBuffer = null;
        }

        private static IBinary Create(Action<NativeStore, IBinaryWriter> save, Action<NativeStore, IBinaryReader> load)
        {
            return Binary.Create(new Settings { SerializationMode = Mode.Tree, UseSerializedVersionId = false, SupportSerializationHooks = true }
                .MarkSerializable(x => true)
                .RegisterCustomSerializer(save, load));
        }
    }
}
