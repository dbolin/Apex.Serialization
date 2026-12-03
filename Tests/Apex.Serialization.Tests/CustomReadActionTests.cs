using System;
using System.IO;
using System.Linq;
using Apex.Serialization.Extensions;
using FluentAssertions;
using Xunit;

namespace Apex.Serialization.Tests
{
    public class CustomReadActionTests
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

        public class PairBase
        {
            public int BaseValue;
        }

        public sealed class PairOverABase : PairBase
        {
            private int _own;

            public PairOverABase(int own)
            {
                _own = own;
            }

            public (int Base, int Own) Values
            {
                get => (BaseValue, _own);
                set => (BaseValue, _own) = value;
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
        public void AClassOverABaseClassWithAFieldIsReadByItsReadActionWithFlatteningOff()
        {
            var settings = SettingsFor(Mode.Graph).RegisterCustomSerializer<PairOverABase>(SavePairOverABase, LoadPairOverABase);
            settings.FlattenClassHierarchy = false;

            ShouldBeReadByItsReadAction(settings, new PairOverABase(6) { BaseValue = 5 }, x => x.Values);
        }

        [Fact]
        public void AGenericClassRegisteredByItsDefinitionIsReadByItsReadAction()
        {
            var settings = SettingsFor(Mode.Tree)
                .RegisterCustomSerializer(typeof(GenericPair<>), typeof(CustomReadActionTests), nameof(SaveGenericPair), nameof(LoadGenericPair));

            ShouldBeReadByItsReadAction(settings, new GenericPair<int>(5, 6), x => x.Values);
        }

        private static void ShouldBeReadByItsReadAction<T>(Settings settings, T written, Func<T, object> shown)
            where T : class
        {
            using var binary = Binary.Create(settings);

            var alone = WriteThenRead(binary, written);
            var held = WriteThenRead(binary, new Holder<T> { Before = 1, Value = written, After = 2 });

            shown(alone).Should().Be(shown(written), "it was read as the root object");
            (held.Before, shown(held.Value), held.After).Should().Be((1, shown(written), 2), "it was read as a field of another object");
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

        private static void SavePairOverABase(PairOverABase value, IBinaryWriter writer)
        {
            writer.Write(value.Values.Base + Shift);
            writer.Write(value.Values.Own + Shift);
        }

        private static void LoadPairOverABase(PairOverABase value, IBinaryReader reader)
        {
            var baseValue = reader.Read<int>() - Shift;
            value.Values = (baseValue, reader.Read<int>() - Shift);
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
    }
}
