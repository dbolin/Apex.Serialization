using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Apex.Serialization.Extensions;
using FluentAssertions;
using Xunit;
using BufferedStream = Apex.Serialization.Internal.BufferedStream;

namespace Apex.Serialization.Tests
{
    public unsafe class CustomBlockSerializationTests
    {
        public struct Padded
        {
            public byte A;
            public long B;
        }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        public struct Sized
        {
            public int Id;
            public long Value;
        }

        public struct Link
        {
            public long Id;
            private Padded* _next;

            public Padded* Next
            {
                get => _next;
                set => _next = value;
            }
        }

        public struct Linked
        {
            public int Tag;
            public Link Link;
        }

        public struct Callback
        {
            public int Tag;
            public delegate*<void> Call;
        }

        public sealed class Refused
        {
        }

        public enum Kind
        {
            Plain,
            Other,
        }

        public struct Pair
        {
            public int First;
            public int Second;
        }

        public struct Composite
        {
            public long Id;
            public Pair Pair;
            public Kind Kind;
            public int Count;
        }

        public sealed class NativeStore<T> : IDisposable
            where T : unmanaged
        {
            private T* _items;
            private int _count;

            public NativeStore(int count)
            {
                Allocate(count);
            }

            public Span<T> Items => new Span<T>(_items, _count);

            public static void Save(NativeStore<T> store, IBinaryWriter writer)
            {
                writer.Write(store._count);
                writer.WriteValues<T>(store.Items);
            }

            public static void Load(NativeStore<T> store, IBinaryReader reader)
            {
                store.Allocate(reader.Read<int>());
                reader.ReadValues(store.Items);
            }

            public void Dispose()
            {
                NativeMemory.Free(_items);
                _items = null;
                _count = 0;
            }

            private void Allocate(int count)
            {
                _items = (T*)NativeMemory.Alloc((nuint)count, (nuint)sizeof(T));
                _count = count;
            }
        }

        public sealed class Label
        {
            public string? Text;
            public int Number;
        }

        public sealed class Surrounded<T> : IDisposable
            where T : unmanaged
        {
            public int FillerBytes;
            public Label? Before;
            public NativeStore<T>? Store;
            public NativeStore<T>? SameStore;
            public Label? After;

            public static void Save(Surrounded<T> value, IBinaryWriter writer)
            {
                writer.Write(value.FillerBytes);
                for (var i = 0; i < value.FillerBytes / sizeof(long); ++i)
                {
                    writer.Write((long)i);
                }

                writer.WriteObject(value.Before);
                writer.WriteObject(value.Store);
                writer.WriteObject(value.SameStore);
                writer.WriteObject(value.After);
            }

            public static void Load(Surrounded<T> value, IBinaryReader reader)
            {
                value.FillerBytes = reader.Read<int>();
                for (var i = 0; i < value.FillerBytes / sizeof(long); ++i)
                {
                    reader.Read<long>();
                }

                value.Before = reader.ReadObject<Label?>();
                value.Store = reader.ReadObject<NativeStore<T>?>();
                value.SameStore = reader.ReadObject<NativeStore<T>?>();
                value.After = reader.ReadObject<Label?>();
            }

            public void Dispose()
            {
                Store?.Dispose();
                SameStore?.Dispose();
            }
        }

        public sealed class Blob
        {
            public byte[] Bytes = [];

            public static void Save(Blob blob, IBinaryWriter writer)
            {
                writer.Write(blob.Bytes.Length);
                writer.WriteBytes(blob.Bytes);
            }

            public static void Load(Blob blob, IBinaryReader reader)
            {
                blob.Bytes = new byte[reader.Read<int>()];
                reader.ReadBytes(blob.Bytes);
            }
        }

        private delegate void Fill<T>(ref T value, int index);

        private const byte FirstPoison = 0xAA;
        private const byte SecondPoison = 0x55;

        private const int LongerThanTheBuffer = 5 * BufferedStream.MaxSize / 2 + 64;

        public static TheoryData<string, int, int> BlockLengths() => new TheoryData<string, int, int>
        {
            { "empty", 0, 0 },
            { "inside the buffer", 0, 192 },
            { "across the end of the buffer", BufferedStream.MaxSize - 1024, 2048 },
            { "longer than the buffer", 0, LongerThanTheBuffer },
        };

        [Theory]
        [MemberData(nameof(BlockLengths))]
        public void AStoreOfAnyLengthReadsBackWithWhatSurroundsIt(string length, int fillerBytes, int blockBytes)
        {
            ShouldReadBack<Padded>(fillerBytes, blockBytes, FillPadded, new MemoryStream(), $"padded values, {length}");
            ShouldReadBack<Sized>(fillerBytes, blockBytes, FillSized, new MemoryStream(), $"values with a declared size, {length}");
        }

        [Fact]
        public void AStoreReadsBackThroughAStreamThatCannotSeekAndSuppliesAFewBytesAtATime()
        {
            ShouldReadBack<Padded>(0, LongerThanTheBuffer, FillPadded, new ForwardOnlyStream(bytesPerRead: 1000), "padded values");
            ShouldReadBack<Sized>(0, LongerThanTheBuffer, FillSized, new ForwardOnlyStream(bytesPerRead: 1000), "values with a declared size");
        }

        [Fact]
        public void AStoreReferencedTwiceReadsBackAsOneStoreInGraphMode()
        {
            using var written = SurroundedStore<Padded>(BufferedStream.MaxSize - 1024, 128, FillPadded);

            using var read = WriteThenRead(StoreSettings(Mode.Graph), written, new MemoryStream());

            ShouldMatch(read, written, FillPadded, "graph mode");
            read.SameStore.Should().BeSameAs(read.Store);
        }

        [Fact]
        public void PaddedValuesWriteTheBytesAnArrayOfThemWritesAndNothingElse()
        {
            const int count = 70_000;
            var array = new Padded[count];
            FillPoisoned(array.AsSpan(), SecondPoison, FillPadded);
            using var store = Store<Padded>(count, FillPadded, FirstPoison);
            using var writingOnlyTheCount = Binary.Create(BaseSettings(Mode.Tree, versionIds: false).RegisterCustomSerializer<NativeStore<Padded>>(
                (value, writer) => writer.Write(value.Items.Length),
                (_, _) => { }));

            var fromArray = WrittenTail(array, count * sizeof(Padded));
            var fromStore = WrittenTail(store, count * sizeof(Padded));

            fromStore.AsSpan().SequenceEqual(fromArray).Should().BeTrue();
            WrittenLength(store).Should().Be(Written(writingOnlyTheCount, store).Length + count * sizeof(Padded));
        }

        [Fact]
        public void ValuesWithADeclaredSizeWriteTheirMemoryAsAnArrayOfThemDoes()
        {
            const int count = 20_000;
            var array = new Sized[count];
            FillEach(array.AsSpan(), FillSized);
            using var store = Store<Sized>(count, FillSized);

            var fromArray = WrittenTail(array, count * sizeof(Sized));
            var fromStore = WrittenTail(store, count * sizeof(Sized));

            fromStore.AsSpan().SequenceEqual(fromArray).Should().BeTrue();
            fromStore.AsSpan().SequenceEqual(MemoryMarshal.AsBytes(store.Items)).Should().BeTrue();
        }

        [Fact]
        public void RawBytesAreWrittenAsTheyAreWithNothingElseAndReadBack()
        {
            var blob = new Blob { Bytes = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray() };
            using var writingOnlyTheCount = Binary.Create(BaseSettings(Mode.Tree, versionIds: false).RegisterCustomSerializer<Blob>(
                (value, writer) => writer.Write(value.Bytes.Length),
                (_, _) => { }));

            var written = WrittenTail(blob, blob.Bytes.Length);
            var read = WriteThenRead(StoreSettings(Mode.Tree), blob, new MemoryStream());

            written.Should().Equal(blob.Bytes);
            WrittenLength(blob).Should().Be(Written(writingOnlyTheCount, blob).Length + blob.Bytes.Length);
            read.Bytes.Should().Equal(blob.Bytes);
        }

        [Fact]
        public void ARunSplitAcrossSeveralCallsWritesTheSameBytesAndReadsBack()
        {
            const int writtenAtATime = 30_001;
            const int readAtATime = 50_000;
            using var written = Store<Padded>(3 * BufferedStream.MaxSize / sizeof(Padded), FillPadded, FirstPoison);
            using var destination = new NativeStore<Padded>(written.Items.Length);
            using var inPieces = Binary.Create(BaseSettings(Mode.Tree, versionIds: false).RegisterCustomSerializer<NativeStore<Padded>>(
                (store, writer) =>
                {
                    writer.Write(store.Items.Length);
                    for (var done = 0; done < store.Items.Length; done += writtenAtATime)
                    {
                        writer.WriteValues<Padded>(store.Items.Slice(done, Math.Min(writtenAtATime, store.Items.Length - done)));
                    }
                },
                (_, reader) =>
                {
                    var count = reader.Read<int>();
                    for (var done = 0; done < count; done += readAtATime)
                    {
                        reader.ReadValues(destination.Items.Slice(done, Math.Min(readAtATime, count - done)));
                    }
                }));
            using var inOneCall = Binary.Create(StoreSettings(Mode.Tree, versionIds: false));

            var data = Written(inPieces, written);
            using var read = inPieces.Read<NativeStore<Padded>>(new MemoryStream(data));

            data.AsSpan().SequenceEqual(Written(inOneCall, written)).Should().BeTrue();
            ShouldHold(destination.Items, written.Items.Length, FillPadded, "read in pieces");
        }

        [Fact]
        public void AStoreReadFromDataThatEndsEarlyThrowsBeforeItsReaderGoesOn()
        {
            using var written = Store<Padded>(3 * BufferedStream.MaxSize / sizeof(Padded), FillPadded);
            using var destination = new NativeStore<Padded>(written.Items.Length);
            var wentOn = false;
            using var binary = Binary.Create(BaseSettings(Mode.Tree).RegisterCustomSerializer<NativeStore<Padded>>(
                NativeStore<Padded>.Save,
                (_, reader) =>
                {
                    reader.ReadValues(destination.Items.Slice(0, reader.Read<int>()));
                    wentOn = true;
                }));
            var data = Written(binary, written);

            var read = () => binary.Read<NativeStore<Padded>>(new MemoryStream(data, 0, data.Length / 2));

            read.Should().Throw<EndOfStreamException>();
            wentOn.Should().BeFalse();
        }

        [Fact]
        public void BytesReadFromDataThatEndsEarlyThrowBeforeTheirReaderGoesOn()
        {
            var wentOn = false;
            using var binary = Binary.Create(BaseSettings(Mode.Tree).RegisterCustomSerializer<Blob>(
                Blob.Save,
                (blob, reader) =>
                {
                    blob.Bytes = new byte[reader.Read<int>()];
                    reader.ReadBytes(blob.Bytes);
                    wentOn = true;
                }));
            var data = Written(binary, new Blob { Bytes = new byte[5000] });

            var read = () => binary.Read<Blob>(new MemoryStream(data, 0, data.Length / 2));

            read.Should().Throw<EndOfStreamException>();
            wentOn.Should().BeFalse();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ARunOfValuesHoldingAPointerIsRefusedOnWriteAndOnRead(bool throughInheritedMembers)
        {
            ShouldRefuseARunOf<Linked>(throughInheritedMembers);
        }

        [Fact]
        public void ARunOfValuesHoldingAFunctionPointerIsRefusedOnWriteAndOnRead()
        {
            ShouldRefuseARunOf<Callback>(throughInheritedMembers: false);
        }

        [Fact]
        public void ARunOfValuesHoldingOtherValuesAndNoPointerReadsBack()
        {
            using var written = Store<Composite>(1000, FillComposite);
            var settings = BaseSettings(Mode.Tree)
                .RegisterCustomSerializer<NativeStore<Composite>>(NativeStore<Composite>.Save, NativeStore<Composite>.Load);

            using var read = WriteThenRead(settings, written, new MemoryStream());

            ShouldHold(read.Items, 1000, FillComposite, "values holding a struct and an enum");
        }

        private static void ShouldRefuseARunOf<T>(bool throughInheritedMembers)
            where T : unmanaged
        {
            Settings RunOfValues() => BaseSettings(Mode.Tree, versionIds: false).RegisterCustomSerializer<Refused>(
                (_, writer) => (throughInheritedMembers ? new ForwardingWriter(writer) : writer).WriteValues<T>(new T[1]),
                (_, reader) => (throughInheritedMembers ? new ForwardingReader(reader) : reader).ReadValues(new T[1].AsSpan()));
            using var writing = Binary.Create(RunOfValues());
            using var reading = Binary.Create(RunOfValues());
            using var writingBytes = Binary.Create(BaseSettings(Mode.Tree, versionIds: false).RegisterCustomSerializer<Refused>(
                (_, writer) => writer.WriteBytes(new byte[sizeof(T)]),
                (_, _) => { }));

            var write = () => writing.Write(new Refused(), new MemoryStream());
            var read = () => reading.Read<Refused>(new MemoryStream(Written(writingBytes, new Refused())));

            write.Should().Throw<NotSupportedException>();
            read.Should().Throw<NotSupportedException>();
        }

        [Fact]
        public void AClassHoldingAPointerIsRefusedUnlessItsOwnSerializerSavesIt()
        {
            using var store = Store<Padded>(3, FillPadded);
            using var withoutItsSerializer = Binary.Create(BaseSettings(Mode.Tree));

            var write = () => withoutItsSerializer.Write(store, new MemoryStream());
            using var read = WriteThenRead(StoreSettings(Mode.Tree), store, new MemoryStream());

            write.Should().Throw<NotSupportedException>();
            ShouldHold(read.Items, 3, FillPadded, "saved by its own serializer");
        }

        [Fact]
        public void AWriterAndReaderWithoutBlockMembersOfTheirOwnWriteAndReadTheSameBytes()
        {
            using var store = Store<Padded>(1000, FillPadded);
            var blob = new Blob { Bytes = [1, 2, 3, 4, 5] };
            using var direct = Binary.Create(StoreSettings(Mode.Tree, versionIds: false));
            using var forwarding = Binary.Create(BaseSettings(Mode.Tree, versionIds: false)
                .RegisterCustomSerializer<NativeStore<Padded>>(
                    (value, writer) => NativeStore<Padded>.Save(value, new ForwardingWriter(writer)),
                    (value, reader) => NativeStore<Padded>.Load(value, new ForwardingReader(reader)))
                .RegisterCustomSerializer<Blob>(
                    (value, writer) => Blob.Save(value, new ForwardingWriter(writer)),
                    (value, reader) => Blob.Load(value, new ForwardingReader(reader))));

            var storeBytes = Written(forwarding, store);
            var blobBytes = Written(forwarding, blob);
            using var readStore = forwarding.Read<NativeStore<Padded>>(new MemoryStream(storeBytes));
            var readBlob = forwarding.Read<Blob>(new MemoryStream(blobBytes));

            storeBytes.Should().Equal(Written(direct, store));
            blobBytes.Should().Equal(Written(direct, blob));
            ShouldHold(readStore.Items, 1000, FillPadded, "read value by value");
            readBlob.Bytes.Should().Equal(blob.Bytes);
        }

        private static void ShouldReadBack<T>(int fillerBytes, int blockBytes, Fill<T> fill, Stream stream, string because)
            where T : unmanaged
        {
            using var written = SurroundedStore(fillerBytes, blockBytes / sizeof(T), fill);

            using var read = WriteThenRead(StoreSettings(Mode.Tree), written, stream);

            ShouldMatch(read, written, fill, because);
        }

        private static void ShouldMatch<T>(Surrounded<T> read, Surrounded<T> written, Fill<T> fill, string because)
            where T : unmanaged
        {
            var count = written.Store!.Items.Length;
            ShouldHold(read.Store!.Items, count, fill, because);
            ShouldHold(read.SameStore!.Items, count, fill, because);
            (read.Before!.Text, read.Before.Number).Should().Be((written.Before!.Text, written.Before.Number), because);
            (read.After!.Text, read.After.Number).Should().Be((written.After!.Text, written.After.Number), because);
        }

        private static void ShouldHold<T>(Span<T> items, int count, Fill<T> fill, string because)
            where T : unmanaged
        {
            items.Length.Should().Be(count, because);
            for (var i = 0; i < items.Length; ++i)
            {
                var expected = default(T);
                fill(ref expected, i);
                if (!BytesOf(ref items[i]).SequenceEqual(BytesOf(ref expected)))
                {
                    Assert.Fail($"Value {i} of {count} read back as {Convert.ToHexString(BytesOf(ref items[i]))}, not {Convert.ToHexString(BytesOf(ref expected))} ({because})");
                }
            }
        }

        private static Span<byte> BytesOf<T>(ref T value)
            where T : unmanaged
        {
            return MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1));
        }

        private static Surrounded<T> SurroundedStore<T>(int fillerBytes, int count, Fill<T> fill)
            where T : unmanaged
        {
            var store = Store(count, fill);
            return new Surrounded<T>
            {
                FillerBytes = fillerBytes,
                Before = new Label { Text = "before", Number = 1 },
                Store = store,
                SameStore = store,
                After = new Label { Text = "after", Number = 2 },
            };
        }

        private static NativeStore<T> Store<T>(int count, Fill<T> fill, byte poison = FirstPoison)
            where T : unmanaged
        {
            var store = new NativeStore<T>(count);
            FillPoisoned(store.Items, poison, fill);
            return store;
        }

        private static void FillPoisoned<T>(Span<T> values, byte poison, Fill<T> fill)
            where T : unmanaged
        {
            MemoryMarshal.AsBytes(values).Fill(poison);
            FillEach(values, fill);
        }

        private static void FillEach<T>(Span<T> values, Fill<T> fill)
            where T : unmanaged
        {
            for (var i = 0; i < values.Length; ++i)
            {
                fill(ref values[i], i);
            }
        }

        private static void FillPadded(ref Padded value, int index)
        {
            value.A = (byte)(index + 1);
            value.B = index * 0x0101010101L + 1;
        }

        private static void FillSized(ref Sized value, int index)
        {
            BytesOf(ref value).Fill((byte)(index * 3 + 1));
            value.Id = index;
            value.Value = ~(long)index;
        }

        private static void FillComposite(ref Composite value, int index)
        {
            value.Id = index;
            value.Pair = new Pair { First = index + 1, Second = ~index };
            value.Kind = (Kind)(index % 2);
            value.Count = index * 3;
        }

        private static Settings BaseSettings(Mode mode, bool versionIds = true)
        {
            return new Settings { SerializationMode = mode, SupportSerializationHooks = true, UseSerializedVersionId = versionIds }
                .MarkSerializable(_ => true);
        }

        private static Settings StoreSettings(Mode mode, bool versionIds = true)
        {
            return BaseSettings(mode, versionIds)
                .RegisterCustomSerializer<NativeStore<Padded>>(NativeStore<Padded>.Save, NativeStore<Padded>.Load)
                .RegisterCustomSerializer<NativeStore<Sized>>(NativeStore<Sized>.Save, NativeStore<Sized>.Load)
                .RegisterCustomSerializer<Surrounded<Padded>>(Surrounded<Padded>.Save, Surrounded<Padded>.Load)
                .RegisterCustomSerializer<Surrounded<Sized>>(Surrounded<Sized>.Save, Surrounded<Sized>.Load)
                .RegisterCustomSerializer<Blob>(Blob.Save, Blob.Load);
        }

        private static T WriteThenRead<T>(Settings settings, T value, Stream stream)
        {
            using var binary = Binary.Create(settings);
            binary.Write(value, stream);
            if (stream.CanSeek)
            {
                stream.Position = 0;
            }

            return binary.Read<T>(stream);
        }

        private static byte[] WrittenTail<T>(T value, int byteCount)
        {
            using var binary = Binary.Create(StoreSettings(Mode.Tree, versionIds: false));
            return Written(binary, value)[^byteCount..];
        }

        private static int WrittenLength<T>(T value)
        {
            using var binary = Binary.Create(StoreSettings(Mode.Tree, versionIds: false));
            return Written(binary, value).Length;
        }

        private static byte[] Written<T>(IBinary binary, T value)
        {
            using var stream = new MemoryStream();
            binary.Write(value, stream);
            return stream.ToArray();
        }

        private sealed class ForwardingWriter(IBinaryWriter inner) : IBinaryWriter
        {
            public void Write(string input) => inner.Write(input);
            public void Write<T>(T value) where T : struct => inner.Write(value);
            public void WriteObject<T>(T value) => inner.WriteObject(value);
        }

        private sealed class ForwardingReader(IBinaryReader inner) : IBinaryReader
        {
            public string? Read() => inner.Read();
            public T Read<T>() where T : struct => inner.Read<T>();
            public T ReadObject<T>() => inner.ReadObject<T>();
        }

        private sealed class ForwardOnlyStream(int bytesPerRead) : Stream
        {
            private readonly MemoryStream _written = new MemoryStream();
            private int _read;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var supplied = (int)Math.Min(Math.Min(count, bytesPerRead), _written.Length - _read);
                _written.GetBuffer().AsSpan(_read, supplied).CopyTo(buffer.AsSpan(offset));
                _read += supplied;
                return supplied;
            }

            public override void Write(byte[] buffer, int offset, int count) => _written.Write(buffer, offset, count);
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
