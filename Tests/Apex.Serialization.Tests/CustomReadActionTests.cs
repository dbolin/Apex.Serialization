using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Apex.Serialization.Extensions;
using FluentAssertions;
using Xunit;

namespace Apex.Serialization.Tests
{
    public unsafe class CustomReadActionTests
    {
        private const int Shift = 1000;

        public sealed class Pair
        {
            private int _a;
            private int _b;

            public Pair(int a, int b)
            {
                _a = a;
                _b = b;
            }

            public (int A, int B) Values
            {
                get => (_a, _b);
                set => (_a, _b) = value;
            }
        }

        public sealed class GenericPair<T>
            where T : struct
        {
            private T _a;
            private T _b;

            public GenericPair(T a, T b)
            {
                _a = a;
                _b = b;
            }

            public (T A, T B) Values
            {
                get => (_a, _b);
                set => (_a, _b) = value;
            }
        }

        public sealed class PointerStore<T> : IDisposable
            where T : unmanaged
        {
            private T* _items;
            private int _count;

            public PointerStore(T* items, int count)
            {
                _items = items;
                _count = count;
            }

            public Span<T> Items => new Span<T>(_items, _count);

            public static PointerStore<T> Of(params T[] items)
            {
                var store = new PointerStore<T>(null, 0);
                store.Allocate(items.Length);
                items.CopyTo(store.Items);
                return store;
            }

            public void Allocate(int count)
            {
                _items = (T*)NativeMemory.Alloc((nuint)count, (nuint)sizeof(T));
                _count = count;
            }

            public void Dispose()
            {
                NativeMemory.Free(_items);
                _items = null;
            }
        }

        public sealed class Holder<T>
            where T : class
        {
            public int Before;
            public required T Value;
            public int After;
        }

        [Theory]
        [InlineData(Mode.Tree)]
        [InlineData(Mode.Graph)]
        public void AClassWithAConstructorThatAssignsEveryFieldIsReadByItsReadAction(Mode mode)
        {
            var settings = SettingsFor(mode).RegisterCustomSerializer<Pair>(SavePair, LoadPair);

            ShouldBeReadByItsReadAction(settings, new Pair(5, 6), x => x.Values);
        }

        [Theory]
        [InlineData(Mode.Tree)]
        [InlineData(Mode.Graph)]
        public void AnArrayOfClassesWithSuchAConstructorIsReadByTheirReadAction(Mode mode)
        {
            var settings = SettingsFor(mode).RegisterCustomSerializer<Pair>(SavePair, LoadPair);

            ShouldBeReadByItsReadAction(settings, new[] { new Pair(5, 6), new Pair(7, 8) }, x => string.Join(" ", x.Select(pair => pair.Values)));
        }

        [Fact]
        public void AGenericClassRegisteredByItsDefinitionIsReadByItsReadAction()
        {
            var settings = SettingsFor(Mode.Tree)
                .RegisterCustomSerializer(typeof(GenericPair<>), typeof(CustomReadActionTests), nameof(SaveGenericPair), nameof(LoadGenericPair));

            ShouldBeReadByItsReadAction(settings, new GenericPair<int>(5, 6), x => x.Values);
        }

        [Theory]
        [InlineData(Mode.Tree)]
        [InlineData(Mode.Graph)]
        public void AStoreHoldingItsMemoryAsAGenericPointerIsReadByItsReadAction(Mode mode)
        {
            var settings = SettingsFor(mode).RegisterCustomSerializer<PointerStore<long>>(SaveStore, LoadStore);
            using var store = PointerStore<long>.Of(7, 8, 9);

            ShouldBeReadByItsReadAction(settings, store, x => string.Join(" ", x.Items.ToArray()));
        }

        private static void ShouldBeReadByItsReadAction<T>(Settings settings, T written, Func<T, object> shown)
            where T : class
        {
            using var binary = Binary.Create(settings);

            var alone = WriteThenRead(binary, written);
            var held = WriteThenRead(binary, new Holder<T> { Before = 1, Value = written, After = 2 });

            try
            {
                shown(alone).Should().Be(shown(written), "it was read as the root object");
                (held.Before, shown(held.Value), held.After).Should().Be((1, shown(written), 2), "it was read as a field of another object");
            }
            finally
            {
                (alone as IDisposable)?.Dispose();
                (held.Value as IDisposable)?.Dispose();
            }
        }

        private static T WriteThenRead<T>(IBinary binary, T value)
        {
            using var stream = new MemoryStream();
            binary.Write(value, stream);
            stream.Position = 0;
            return binary.Read<T>(stream);
        }

        private static Settings SettingsFor(Mode mode)
        {
            return new Settings { SerializationMode = mode, SupportSerializationHooks = true }.MarkSerializable(_ => true);
        }

        private static void SavePair(Pair value, IBinaryWriter writer)
        {
            writer.Write(value.Values.A + Shift);
            writer.Write(value.Values.B + Shift);
        }

        private static void LoadPair(Pair value, IBinaryReader reader)
        {
            var a = reader.Read<int>() - Shift;
            value.Values = (a, reader.Read<int>() - Shift);
        }

        private static void SaveGenericPair<T>(GenericPair<T> value, IBinaryWriter writer)
            where T : struct
        {
            writer.Write(value.Values.B);
            writer.Write(value.Values.A);
        }

        private static void LoadGenericPair<T>(GenericPair<T> value, IBinaryReader reader)
            where T : struct
        {
            var b = reader.Read<T>();
            value.Values = (reader.Read<T>(), b);
        }

        private static void SaveStore<T>(PointerStore<T> store, IBinaryWriter writer)
            where T : unmanaged
        {
            writer.Write(store.Items.Length);
            writer.WriteValues<T>(store.Items);
        }

        private static void LoadStore<T>(PointerStore<T> store, IBinaryReader reader)
            where T : unmanaged
        {
            store.Allocate(reader.Read<int>());
            reader.ReadValues(store.Items);
        }
    }
}
