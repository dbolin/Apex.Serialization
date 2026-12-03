using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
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

        public class ConstrainedBase<T>
        {
            public int BaseValue;
        }

        public class OnlyOverValueTypes<T> : ConstrainedBase<T>
            where T : struct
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

        public class EarlyBase
        {
            public int BaseValue;
        }

        public sealed class Holder<T>
        {
            public int Before;
            public T? Value;
            public int After;
        }

        public sealed class WrittenByAnAction
        {
            [NonSerialized]
            public object[]? Value;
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

        [Theory]
        [InlineData(typeof(MixedBase<int, string>))]
        [InlineData(typeof(PairBase<int, string>))]
        [InlineData(typeof(ConstrainedBase<string>))]
        public void AClosedGenericClassNoSubclassCanBeConstructedOverIsWrittenWithoutItsType(Type declared)
        {
            StaticTypeInfo.IsSealedOrHasNoDescendents(declared).Should().BeTrue();
        }

        [Fact]
        public void ACoreLibraryClassIsWrittenWithoutItsTypeThoughAnotherAssemblyKeepsASubclassOfItToItself()
        {
            StaticTypeInfo.IsSealedOrHasNoDescendents(typeof(Tuple<long>)).Should().BeTrue();
        }

        [Fact]
        public void ASubclassAnotherAssemblyKeepsToItselfIsRefusedWhereItsCoreLibraryBaseClassIsDeclared()
        {
            Action write = () => RoundTrip(Held<Tuple<long>>(new KeptToThisAssembly<long>(5)));

            write.Should().Throw<InvalidOperationException>().WithMessage("*KeptToThisAssembly*Tuple*");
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
        public void ASubclassLoadedAfterItsBaseClassWasWrittenIsRefusedWhereTheBaseClassIsDeclared()
        {
            RoundTrip(Held(new EarlyBase { BaseValue = 5 }));
            var late = Activator.CreateInstance(SubclassOfEarlyBaseLoadedNow()).As<EarlyBase>();

            Action write = () => RoundTrip(Held(late));

            write.Should().Throw<InvalidOperationException>().WithMessage("*Late.Subclass*EarlyBase*");
        }

        [Fact]
        public void AnArrayOfASubclassLoadedAfterAnArrayOfItsBaseClassWasWrittenIsRefusedWhereThatArrayIsDeclared()
        {
            RoundTrip(Held(new[] { new EarlyBase { BaseValue = 5 } }));
            var late = Array.CreateInstance(SubclassOfEarlyBaseLoadedNow(), 0).As<EarlyBase[]>();

            Action write = () => RoundTrip(Held(late));

            write.Should().Throw<InvalidOperationException>().WithMessage("*Late.Subclass[]*EarlyBase[]*");
        }

        [Fact]
        public void AnArrayOfASubclassLoadedAfterAnArrayOfItsBaseClassWasWrittenIsRefusedWhenReadWhereThatArrayIsDeclared()
        {
            RoundTrip(Held(new[] { new EarlyBase { BaseValue = 5 } }));
            var late = Array.CreateInstance(SubclassOfEarlyBaseLoadedNow(), 0).As<object[]>();
            using var binary = Binary.Create(new Settings().MarkSerializable(_ => true));
            using var stream = new MemoryStream();
            // Stands in for a process that loaded the subclass before it first wrote EarlyBase, which writes the same bytes.
            binary.Write(late, stream);
            stream.Position = 0;

            Action read = () => binary.Read<EarlyBase[]>(stream);

            read.Should().Throw<InvalidDataException>().WithMessage("*EarlyBase[]*");
        }

        [Fact]
        public void ASubclassReadsBackWholeWhereItsBaseClassFromTheSameLateLoadedAssemblyIsDeclared()
        {
            RoundTrip(Held(new EarlyBase { BaseValue = 5 }));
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

        private static Type SubclassOfEarlyBaseLoadedNow()
        {
            var assembly = EmitAndLoad(module =>
            {
                var subclass = module.DefineType("Late.Subclass", TypeAttributes.Public, typeof(EarlyBase));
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
