using System.IO;
using FluentAssertions;
using Xunit;

namespace Apex.Serialization.Tests
{
    public class EqualObjectsTests
    {
        public sealed class Keyed
        {
            public int Id;
            public string? Name;

            public override bool Equals(object? obj) => obj is Keyed other && other.Id == Id;

            public override int GetHashCode() => Id;
        }

        public sealed class Pair
        {
            public Keyed? First;
            public Keyed? Second;
        }

        [Fact]
        public void TwoObjectsThatAreEqualAreWrittenOnceAndReadBackAsOneObjectInGraphMode()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph }.MarkSerializable(_ => true));
            var first = new Keyed { Id = 5, Name = "first" };

            var payload = Written(binary, new Pair { First = first, Second = new Keyed { Id = 5, Name = "second" } });

            payload.Should().Equal(Written(binary, new Pair { First = first, Second = first }));
            var read = binary.Read<Pair>(new MemoryStream(payload));
            read.Second.Should().BeSameAs(read.First);
        }

        private static byte[] Written<T>(IBinary binary, T value)
        {
            using var stream = new MemoryStream();
            binary.Write(value, stream);
            return stream.ToArray();
        }
    }
}
