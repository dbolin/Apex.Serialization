using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using Apex.Serialization.Extensions;
using Apex.Serialization.Internal.Reflection;
using FluentAssertions;
using Xunit;

namespace Apex.Serialization.Tests
{
    public class SubclassOfDeclaredTypeTests : AbstractSerializerTestBase
    {
        public class Base<T>
        {
            public int BaseValue;
        }

        public class OverItsParameter<T> : Base<T>
        {
            public int Own;
        }

        public class ArrayBase<T>
        {
            public int BaseValue;
        }

        public class OverAnArrayOfItsParameter<T> : ArrayBase<T[]>
        {
            public int Own;
        }

        public class ListBase<T>
        {
            public int BaseValue;
        }

        public class OverAListOfItsParameter<T> : ListBase<List<T>>
        {
            public int Own;
        }

        public class WideBase<T>
        {
            public int BaseValue;
        }

        public class WithAParameterItsBaseLacks<T, U> : WideBase<T>
        {
            public int Own;
        }

        public class MixedBase<T, U>
        {
            public int BaseValue;
        }

        public class OverOneArgumentOfTwo<T> : MixedBase<long, T>
        {
            public int Own;
        }

        public class PairBase<T, U>
        {
            public int BaseValue;
        }

        public class OverItsParameterTwice<T> : PairBase<T, T>
        {
            public int Own;
        }

        private sealed class KeptToThisAssembly<T> : Tuple<T>
        {
            public KeptToThisAssembly(T item)
                : base(item)
            {
            }
        }

        public class OwnBox<T> : StrongBox<T>
        {
            public int Own;
        }

        public struct HeldByOneTestOnly
        {
        }

        public class GridNode
        {
            public int Id;
            public GridNode?[,]? Cells;
        }

        public sealed class GridLeaf : GridNode
        {
            public int Own;
        }

        public class Shape
        {
            public int BaseValue;
        }

        public sealed class Circle : Shape
        {
            public int Radius;
        }

        public sealed class Square : Shape
        {
            public string? Side;
        }

        public sealed class Triangle : Shape
        {
            public long Height;
        }

        public sealed class Pentagon : Shape
        {
            public double Edge;
        }

        public sealed class Hexagon : Shape
        {
            public byte Corners;
        }

        public class EarlyBase
        {
            public int BaseValue;
        }

        public class AskedOnlyAfterItsSubclassLoaded
        {
            public int BaseValue;
        }

        public sealed class Holder<T>
        {
            public int Before;
            public T? Value;
            public int After;
        }

        public class NotAllowedBase
        {
            public int BaseValue;
        }

        public sealed class AllowedSubclass : NotAllowedBase
        {
            public int Own;
        }

        public unsafe class HoldsAPointer
        {
            public int* Pointer;
        }

        public sealed class WrittenByItsSerializer : HoldsAPointer
        {
            public int Own;
        }

        public sealed class WrittenByAnAction
        {
            [NonSerialized]
            public object[]? Value;
        }

        public sealed class BuiltFromAnArray
        {
            [NonSerialized]
            public object[]? Items;
        }

        public SubclassOfDeclaredTypeTests()
        {
            _modifySettings = settings => settings.MarkSerializable(_ => true);
        }

        public static TheoryData<object> HeldSubclassInstances()
        {
            return new TheoryData<object>
            {
                Held<Base<int>>(new OverItsParameter<int> { BaseValue = 5, Own = 6 }),
                Held<ArrayBase<int[]>>(new OverAnArrayOfItsParameter<int> { BaseValue = 5, Own = 6 }),
                Held<ListBase<List<int>>>(new OverAListOfItsParameter<int> { BaseValue = 5, Own = 6 }),
                Held<WideBase<int>>(new WithAParameterItsBaseLacks<int, string> { BaseValue = 5, Own = 6 }),
                Held<MixedBase<long, string>>(new OverOneArgumentOfTwo<string> { BaseValue = 5, Own = 6 }),
                Held<PairBase<int, int>>(new OverItsParameterTwice<int> { BaseValue = 5, Own = 6 }),
            };
        }

        private static Holder<T>[] Held<T>(T value)
        {
            return new[] { new Holder<T> { Before = 1, Value = value, After = 2 }, new Holder<T> { Before = 3, Value = value, After = 4 } };
        }

        [Theory]
        [MemberData(nameof(HeldSubclassInstances))]
        public void AGenericSubclassInAFieldDeclaredAsItsClosedBaseClassReadsBackWhole(object holders)
        {
            RoundTrip(holders, (written, read) => read.Should().BeEquivalentTo(written, options => options.PreferringRuntimeMemberTypes()));
        }

        [Fact]
        public void AVisibleGenericSubclassOfACoreLibraryClassReadsBackWholeWhereThatClassIsDeclared()
        {
            typeof(StrongBox<>).Assembly.Should().BeSameAs(typeof(object).Assembly, "the test needs a base class from the core library");

            RoundTrip(Held<StrongBox<int>>(new OwnBox<int> { Value = 5, Own = 6 }), (written, read) => read.Should().BeEquivalentTo(written, options => options.PreferringRuntimeMemberTypes()));
        }

        [Fact]
        public void AnArrayThatIsExactlyItsDeclaredTypeIsWrittenWithoutItsType()
        {
            BytesOfValue(Array.Empty<object>()).Should().Be(sizeof(int));
        }

        public static TheoryData<object> CoreLibraryCollectionsAPlatformAssemblySubclasses()
        {
            return new TheoryData<object>
            {
                new List<object>(),
                new List<int>(),
                new Dictionary<string, object>(),
            };
        }

        [Theory]
        [MemberData(nameof(CoreLibraryCollectionsAPlatformAssemblySubclasses))]
        public void AnExactCoreLibraryCollectionAPlatformAssemblySubclassesIsWrittenWithoutItsType<T>(T collection)
            where T : class
        {
            StaticTypeInfo.HasNoDescendents(typeof(T)).Should().BeFalse("the row is about a collection the test process counts a subclass of");

            BytesOfValue(collection).Should().BeLessThan(BytesOfValue<object>(collection));
        }

        [Fact]
        public void AnInstanceOfExactlyAClassThatHasSubclassesIsWrittenWithoutItsType()
        {
            BytesOfValue(new Base<int>()).Should().Be(sizeof(int));
        }

        [Fact]
        public void ASubclassTheSettingsAllowReadsBackWholeWhereABaseClassTheyDontAllowIsDeclared()
        {
            using var binary = Binary.Create(new Settings()
                .MarkSerializable(typeof(Holder<>))
                .MarkSerializable(typeof(AllowedSubclass)));
            using var stream = new MemoryStream();
            binary.Write(new Holder<NotAllowedBase> { Value = new AllowedSubclass { BaseValue = 5, Own = 6 } }, stream);
            stream.Position = 0;

            var read = binary.Read<Holder<NotAllowedBase>>(stream);

            read.Value.Should().BeOfType<AllowedSubclass>().Which.Should().BeEquivalentTo(new AllowedSubclass { BaseValue = 5, Own = 6 });
        }

        [Fact]
        public void ASubclassWithACustomSerializerReadsBackWhereABaseClassThatCantBeWrittenIsDeclared()
        {
            using var binary = Binary.Create(new Settings { SupportSerializationHooks = true }
                .MarkSerializable(_ => true)
                .RegisterCustomSerializer<WrittenByItsSerializer>((value, writer) => writer.Write(value.Own), (value, reader) => value.Own = reader.Read<int>()));
            using var stream = new MemoryStream();
            binary.Write(new Holder<HoldsAPointer> { Value = new WrittenByItsSerializer { Own = 6 } }, stream);
            stream.Position = 0;

            var read = binary.Read<Holder<HoldsAPointer>>(stream);

            read.Value.Should().BeOfType<WrittenByItsSerializer>().Which.Own.Should().Be(6);
        }

        [Fact]
        public void SubclassesTheSettingsAllowReadBackWholeAsElementsOfAnArrayOfABaseClassTheyDontAllow()
        {
            using var binary = Binary.Create(new Settings()
                .MarkSerializable(typeof(Holder<>))
                .MarkSerializable(typeof(AllowedSubclass)));
            using var stream = new MemoryStream();
            binary.Write(new Holder<NotAllowedBase[]> { Value = new NotAllowedBase[] { new AllowedSubclass { BaseValue = 5, Own = 6 } }, After = 2 }, stream);
            stream.Position = 0;

            var read = binary.Read<Holder<NotAllowedBase[]>>(stream);

            read.Value.Should().ContainSingle().Which.Should().BeOfType<AllowedSubclass>().Which.Own.Should().Be(6);
            read.After.Should().Be(2);
        }

        [Theory]
        [InlineData(Mode.Tree, 10)]
        [InlineData(Mode.Graph, 0)]
        public void SubclassesWithACustomSerializerReadBackAsElementsOfAnArrayOfABaseClassThatCantBeWritten(Mode mode, int inliningDepth)
        {
            using var binary = Binary.Create(new Settings { SupportSerializationHooks = true, SerializationMode = mode, InliningMaxDepth = inliningDepth }
                .MarkSerializable(_ => true)
                .RegisterCustomSerializer<WrittenByItsSerializer>((value, writer) => writer.Write(value.Own), (value, reader) => value.Own = reader.Read<int>()));
            using var stream = new MemoryStream();
            binary.Write(new Holder<HoldsAPointer[]> { Value = new HoldsAPointer[] { new WrittenByItsSerializer { Own = 6 }, new WrittenByItsSerializer { Own = 7 } }, After = 2 }, stream);
            stream.Position = 0;

            var read = binary.Read<Holder<HoldsAPointer[]>>(stream);

            read.Value.Should().AllBeOfType<WrittenByItsSerializer>().Which.Select(x => x.Own).Should().Equal(6, 7);
            read.After.Should().Be(2);
        }

        [Fact]
        public void ATwoDimensionalArrayOfAClassThatHoldsItReadsEachElementBackInItsCell()
        {
            var heldTwice = new GridNode { Id = 1 };
            var root = new GridNode
            {
                Id = 9,
                Cells = new GridNode?[,]
                {
                    { heldTwice, null, new GridNode { Id = 2 } },
                    { new GridLeaf { Id = 3, Own = 4 }, heldTwice, new GridNode { Id = 5 } },
                },
            };

            RoundTrip(Held(root), (_, read) =>
            {
                Cells(read[1].Value!).Should().Equal("GridNode 1", "null", "GridNode 2", "GridLeaf 3", "GridNode 1", "GridNode 5");
                read[1].After.Should().Be(4);
            });
        }

        private static IEnumerable<string> Cells(GridNode node)
        {
            return node.Cells!.Cast<GridNode?>().Select(x => x == null ? "null" : $"{x.GetType().Name} {x.Id}");
        }

        /// <summary>
        /// The serializer keeps a value's type and declared type among its recent uses only after they have come up
        /// several times, so a test of what a recent use lets through repeats its uses this often first.
        /// </summary>
        private const int OftenEnoughToBeKeptAsRecent = 100;

        [Fact]
        public void SubclassesInTurnWhereTheirBaseClassIsDeclaredEachReadBackAsTheirOwnType()
        {
            var kinds = new Func<int, Shape>[]
            {
                i => new Circle { BaseValue = i, Radius = i + 1 },
                i => new Square { BaseValue = i, Side = i.ToString() },
                i => new Triangle { BaseValue = i, Height = i + 2 },
                i => new Pentagon { BaseValue = i, Edge = i + 0.5 },
                i => new Hexagon { BaseValue = i, Corners = 6 },
            };
            // Three in turn come to stay among the recent uses; five in turn replace each other there.
            var shapes = Enumerable.Range(0, OftenEnoughToBeKeptAsRecent).Select(i => kinds[i % 3](i))
                .Concat(Enumerable.Range(0, OftenEnoughToBeKeptAsRecent).Select(i => kinds[i % kinds.Length](i)))
                .ToArray();

            RoundTrip(new Holder<Shape[]> { Before = 1, Value = shapes, After = 2 },
                (written, read) => read.Should().BeEquivalentTo(written, options => options.PreferringRuntimeMemberTypes().WithStrictOrdering()));
        }

        [Fact]
        public void AnArrayOfIntegersOfTheOtherSignReadsBackAsItsOwnTypeWhereAnArrayOfIntegersIsDeclared()
        {
            RoundTrip(Held((int[])(object)new[] { 1u, uint.MaxValue }), (_, read) =>
            {
                read[1].Value.Should().BeOfType<uint[]>().Which.Should().Equal(1u, uint.MaxValue);
                read[1].After.Should().Be(4);
            });
        }

        [Fact]
        public void AnArrayOfIntegersReadsBackAsItsOwnTypeWhereAnArrayOfAnEnumIsDeclared()
        {
            RoundTrip(Held((DayOfWeek[])(object)new[] { 1, 2 }), (_, read) =>
            {
                read[1].Value.Should().BeOfType<int[]>().Which.Should().Equal(1, 2);
                read[1].After.Should().Be(4);
            });
        }

        /// <summary>
        /// What a held value adds to its holder's bytes over a null: its fields alone when it is written as declared,
        /// and a type reference with the type's name as well when it is written with its type.
        /// </summary>
        private static int BytesOfValue<T>(T value)
            where T : class
        {
            return Written(new Holder<T> { Value = value }).Length - Written(new Holder<T>()).Length;
        }

        private static byte[] Written<T>(T value)
        {
            using var binary = Binary.Create(new Settings().MarkSerializable(_ => true));
            using var stream = new MemoryStream();
            binary.Write(value, stream);
            return stream.ToArray();
        }

        [Fact]
        public void ASubclassAnotherAssemblyKeepsToItselfIsRefusedWhereItsCoreLibraryBaseClassIsDeclared()
        {
            Action write = () => RoundTrip(Held<Tuple<long>>(new KeptToThisAssembly<long>(5)));

            write.Should().Throw<InvalidOperationException>().WithMessage("*KeptToThisAssembly*Tuple*");
        }

        [Fact]
        public void ASubclassIsRefusedWhenItIsTheFirstValueWrittenWhereItsBaseClassIsDeclaredAndNothingIsInlined()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph, FlattenClassHierarchy = false, InliningMaxDepth = 0 }
                .MarkSerializable(_ => true));
            var holder = new Holder<Tuple<HeldByOneTestOnly>> { Value = new KeptToThisAssembly<HeldByOneTestOnly>(default) };

            Action write = () => binary.Write(holder, new MemoryStream());

            write.Should().Throw<InvalidOperationException>().WithMessage("*KeptToThisAssembly*Tuple*");
        }

        [Fact]
        public void ARefusedWriteIsRefusedAgainByTheSameSerializer()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph }.MarkSerializable(_ => true));
            var holder = new Holder<Tuple<long>> { Value = new KeptToThisAssembly<long>(5) };
            Action write = () => binary.Write(holder, new MemoryStream());

            write.Should().Throw<InvalidOperationException>();
            write.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void AValueWrittenWhereTwoDeclaredTypesTakeItIsStillRefusedWhereAThirdDoesnt()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph }.MarkSerializable(_ => true));
            var value = new[] { new KeptToThisAssembly<long>(5) };
            for (var i = 0; i < OftenEnoughToBeKeptAsRecent; ++i)
            {
                binary.Write<object[]>(value, new MemoryStream());
                binary.Write<IComparable[]>(value, new MemoryStream());
            }

            Action write = () => binary.Write<Tuple<long>[]>(value, new MemoryStream());

            write.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void AValueReadWhereTwoDeclaredTypesTakeItIsStillRefusedWhereAThirdDoesnt()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph }.MarkSerializable(_ => true));
            using var stream = new MemoryStream();
            binary.Write<object[]>(new[] { new KeptToThisAssembly<long>(5) }, stream);
            for (var i = 0; i < OftenEnoughToBeKeptAsRecent; ++i)
            {
                stream.Position = 0;
                binary.Read<object[]>(stream).Should().BeOfType<KeptToThisAssembly<long>[]>();
                stream.Position = 0;
                binary.Read<IComparable[]>(stream).Should().BeOfType<KeptToThisAssembly<long>[]>();
            }

            stream.Position = 0;

            Action read = () => binary.Read<Tuple<long>[]>(stream);

            read.Should().Throw<InvalidDataException>();
        }

        [Fact]
        public void ARefusedReadIsRefusedAgainByTheSameSerializer()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph }.MarkSerializable(_ => true));
            using var stream = new MemoryStream();
            binary.Write<object[]>(new[] { new KeptToThisAssembly<long>(5) }, stream);
            Action read = () =>
            {
                stream.Position = 0;
                binary.Read<Tuple<long>[]>(stream);
            };

            read.Should().Throw<InvalidDataException>();
            read.Should().Throw<InvalidDataException>();
        }

        [Fact]
        public void AnArrayInAFieldDeclaredAsAnArrayOfItsElementsBaseTypeReadsBackAsItsOwnType()
        {
            RoundTrip(Held<object[]>(new[] { "a", "b" }), (_, read) =>
            {
                read[1].Value.Should().BeOfType<string[]>().Which.Should().Equal("a", "b");
                read[1].After.Should().Be(4);
            });
        }

        [Fact]
        public void AnArrayOfArraysInAFieldDeclaredAsAnArrayOfArraysOfItsElementsBaseTypeReadsBackAsItsOwnType()
        {
            RoundTrip(Held<object[][]>(new[] { new[] { "a" }, new[] { "b", "c" } }), (_, read) =>
            {
                read[1].Value.Should().BeOfType<string[][]>().Which[1].Should().Equal("b", "c");
                read[1].After.Should().Be(4);
            });
        }

        [Fact]
        public void AnArrayAsTheRootDeclaredAsAnArrayOfItsElementsBaseTypeReadsBackAsItsOwnType()
        {
            RoundTrip<object[]>(new[] { "a", "b" }, (_, read) => read.Should().BeOfType<string[]>().Which.Should().Equal("a", "b"));
        }

        [Fact]
        public void AnArrayACustomActionWritesAsAnArrayOfItsElementsBaseTypeReadsBackAsItsOwnType()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph, SupportSerializationHooks = true }
                .MarkSerializable(_ => true)
                .RegisterCustomSerializer<WrittenByAnAction>((x, writer) => writer.WriteObject(x.Value), (x, reader) => x.Value = reader.ReadObject<object[]>()));
            using var stream = new MemoryStream();
            binary.Write(new WrittenByAnAction { Value = new[] { "a", "b" } }, stream);
            stream.Position = 0;

            var read = binary.Read<WrittenByAnAction>(stream);

            read.Value.Should().BeOfType<string[]>().Which.Should().Equal("a", "b");
        }

        [Fact]
        public void AnArrayOfAnotherTypeReadByACustomInstantiatorIsRefusedInGraphMode()
        {
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph, SupportSerializationHooks = true }
                .MarkSerializable(_ => true)
                .RegisterCustomSerializer<BuiltFromAnArray>((x, writer) => writer.WriteObject(x.Items), (_, _) => { })
                .RegisterCustomInstantiator<BuiltFromAnArray>(reader => new BuiltFromAnArray { Items = reader.ReadObject<object[]>() }));
            using var stream = new MemoryStream();
            binary.Write(new BuiltFromAnArray { Items = new[] { "a", "b" } }, stream);
            stream.Position = 0;

            Action read = () => binary.Read<BuiltFromAnArray>(stream);

            read.Should().Throw<InvalidOperationException>().WithMessage("*during custom instantiation*");
        }

        [Fact]
        public void ASubclassLoadedAfterItsBaseClassWasTakenForOneNothingDerivesFromIsRefusedWhereTheBaseClassIsDeclared()
        {
            TakeForAClassNothingDerivesFrom(typeof(EarlyBase));
            var late = Activator.CreateInstance(SubclassLoadedNow(typeof(EarlyBase))).As<EarlyBase>();

            Action write = () => RoundTrip(Held(late));

            write.Should().Throw<InvalidOperationException>().WithMessage("*Late.Subclass*EarlyBase*");
        }

        [Fact]
        public void ASubclassLoadedAfterItsBaseClassWasTakenForOneNothingDerivesFromReadsBackWholeInTreeMode()
        {
            TakeForAClassNothingDerivesFrom(typeof(EarlyBase));
            var late = Activator.CreateInstance(SubclassLoadedNow(typeof(EarlyBase))).As<EarlyBase>();
            late.BaseValue = 5;
            late.GetType().GetField("Own")?.SetValue(late, 6);

            RoundTrip(Held(late), (written, read) => read.Should().BeEquivalentTo(written, options => options.PreferringRuntimeMemberTypes()),
                settings => settings.SerializationMode == Mode.Tree);
        }

        [Fact]
        public void AnArrayOfASubclassLoadedAfterItsBaseClassWasTakenForOneNothingDerivesFromIsRefusedWhereAnArrayOfTheBaseClassIsDeclared()
        {
            TakeForAClassNothingDerivesFrom(typeof(EarlyBase));
            var late = Array.CreateInstance(SubclassLoadedNow(typeof(EarlyBase)), 0).As<EarlyBase[]>();

            Action write = () => RoundTrip(Held(late));

            write.Should().Throw<InvalidOperationException>().WithMessage("*Late.Subclass[]*EarlyBase[]*");
        }

        [Fact]
        public void AnArrayOfASubclassLoadedAfterItsBaseClassWasTakenForOneNothingDerivesFromIsRefusedWhenReadWhereAnArrayOfTheBaseClassIsDeclared()
        {
            TakeForAClassNothingDerivesFrom(typeof(EarlyBase));
            var late = Array.CreateInstance(SubclassLoadedNow(typeof(EarlyBase)), 0).As<object[]>();
            using var binary = Binary.Create(new Settings { SerializationMode = Mode.Graph }.MarkSerializable(_ => true));
            using var stream = new MemoryStream();
            // Stands in for a process that loaded the subclass before it took EarlyBase for a class nothing derives from, which writes the same bytes.
            binary.Write(late, stream);
            stream.Position = 0;

            Action read = () => binary.Read<EarlyBase[]>(stream);

            read.Should().Throw<InvalidDataException>().WithMessage("*EarlyBase[]*");
        }

        [Fact]
        public void ASubclassLoadedAfterOtherClassesWereAskedAboutReadsBackWholeWhereItsBaseClassIsFirstAskedAboutAfterThat()
        {
            TakeForAClassNothingDerivesFrom(typeof(EarlyBase));
            var late = Activator.CreateInstance(SubclassLoadedNow(typeof(AskedOnlyAfterItsSubclassLoaded))).As<AskedOnlyAfterItsSubclassLoaded>();
            late.BaseValue = 5;
            late.GetType().GetField("Own")?.SetValue(late, 6);

            RoundTrip(Held(late), (written, read) => read.Should().BeEquivalentTo(written, options => options.PreferringRuntimeMemberTypes()));
        }

        [Fact]
        public void ASubclassReadsBackWholeWhereItsBaseClassFromTheSameLateLoadedAssemblyIsDeclared()
        {
            TakeForAClassNothingDerivesFrom(typeof(EarlyBase));
            var assembly = EmitAndLoad(module =>
            {
                var baseClass = module.DefineType("Late.Base", TypeAttributes.Public);
                baseClass.DefineDefaultConstructor(MethodAttributes.Public);
                var baseType = baseClass.CreateType();

                var subclass = module.DefineType("Late.Subclass", TypeAttributes.Public, baseType);
                subclass.DefineField("Own", typeof(int), FieldAttributes.Public);
                subclass.DefineDefaultConstructor(MethodAttributes.Public);
                subclass.CreateType();

                var holder = module.DefineType("Late.Holder", TypeAttributes.Public | TypeAttributes.Sealed);
                holder.DefineField("Value", baseType, FieldAttributes.Public);
                holder.DefineField("After", typeof(int), FieldAttributes.Public);
                holder.DefineDefaultConstructor(MethodAttributes.Public);
                holder.CreateType();
            });
            var value = Create(assembly, "Late.Subclass");
            value.GetType().GetField("Own")?.SetValue(value, 6);
            var holder = Create(assembly, "Late.Holder");
            holder.GetType().GetField("Value")?.SetValue(holder, value);
            holder.GetType().GetField("After")?.SetValue(holder, 2);

            RoundTrip(new[] { holder, holder }, (written, read) => read.Should().BeEquivalentTo(written, options => options.PreferringRuntimeMemberTypes()));
        }

        /// <summary>
        /// Asks what the serializer asks when a value of another type is first written or read where
        /// <paramref name="type"/> is declared, and when it generates the read of a type with no empty constructor that
        /// holds it.  The first question in a process also scans every assembly loaded by then, which a test of an
        /// assembly that loads later needs behind it.
        /// </summary>
        private static void TakeForAClassNothingDerivesFrom(Type type)
        {
            StaticTypeInfo.HasNoDescendents(type).Should().BeTrue($"the test needs {type} taken for a class nothing derives from");
        }

        private static Type SubclassLoadedNow(Type baseClass)
        {
            var assembly = EmitAndLoad(module =>
            {
                var subclass = module.DefineType("Late.Subclass", TypeAttributes.Public, baseClass);
                subclass.DefineField("Own", typeof(int), FieldAttributes.Public);
                subclass.DefineDefaultConstructor(MethodAttributes.Public);
                subclass.CreateType();
            });
            return Create(assembly, "Late.Subclass").GetType();
        }

        private static int _emitted;

        private static Assembly EmitAndLoad(Action<ModuleBuilder> define)
        {
            var name = $"{nameof(SubclassOfDeclaredTypeTests)}.Late{Interlocked.Increment(ref _emitted)}";
            var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            define(builder.DefineDynamicModule(name));
            var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            builder.Save(path);
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        }

        private static object Create(Assembly assembly, string type)
        {
            return assembly.CreateInstance(type) ?? throw new TypeLoadException(type);
        }
    }
}
