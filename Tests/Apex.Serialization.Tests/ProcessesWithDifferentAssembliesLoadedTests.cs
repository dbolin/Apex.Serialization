using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using FluentAssertions;
using Xunit;

namespace Apex.Serialization.Tests
{
    /// <summary>
    /// Each process is stood in for by an <see cref="AssemblyLoadContext"/> that loads its own copy of the
    /// serializer and of the assembly declaring the class, so it has to itself what a process has to itself: the
    /// serializer's static state (what it has asked about each type, the code it generated) and the types it works
    /// with.  The serializer looks for subclasses among the assemblies loaded in the whole process, but the other
    /// context's subclass derives from the other context's copy of the class, so each context sees only its own.
    /// </summary>
    public class ProcessesWithDifferentAssembliesLoadedTests
    {
        private sealed class StandInProcess : AssemblyLoadContext
        {
            private readonly Assembly _serializer;
            private readonly Assembly _declaring;

            public StandInProcess(string name, bool withTheSubclass)
                : base(name)
            {
                _serializer = LoadFromAssemblyPath(typeof(Binary).Assembly.Location);
                _declaring = LoadFromAssemblyPath(Emitted.Value.Declaring);
                if (withTheSubclass)
                {
                    LoadFromAssemblyPath(Emitted.Value.Subclass).GetTypes();
                }
            }

            protected override Assembly? Load(AssemblyName assemblyName)
            {
                return new[] { _serializer, _declaring }.FirstOrDefault(x => x.GetName().Name == assemblyName.Name);
            }

            public Type Declared(string name) => _declaring.GetType(name, true) ?? throw new TypeLoadException(name);

            public bool TakesTheSharedClassForOneNothingDerivesFrom()
            {
                var answer = Serializer("Apex.Serialization.Internal.Reflection.StaticTypeInfo")
                    .GetMethod("HasNoDescendents", BindingFlags.Static | BindingFlags.NonPublic)?.Invoke(null, new object[] { Declared("Shared.Class") });
                return (bool)(answer ?? throw new MissingMethodException("StaticTypeInfo.HasNoDescendents"));
            }

            private Type Serializer(string name) => _serializer.GetType(name, true) ?? throw new TypeLoadException(name);

            public object Binary(bool versionIds, int inliningDepth)
            {
                var settings = Activator.CreateInstance(Serializer("Apex.Serialization.Settings")) ?? throw new TypeLoadException();
                void Set(string property, object value) => settings.GetType().GetProperty(property)?.SetValue(settings, value);
                Set("SerializationMode", Enum.Parse(Serializer("Apex.Serialization.Mode"), "Graph"));
                Set("UseSerializedVersionId", versionIds);
                Set("InliningMaxDepth", inliningDepth);
                Set("FlattenClassHierarchy", false);
                settings.GetType().GetMethod("MarkSerializable", new[] { typeof(Func<Type, bool>) })?.Invoke(settings, new object[] { (Func<Type, bool>)(_ => true) });
                return Serializer("Apex.Serialization.Binary").GetMethod("Create", new[] { settings.GetType() })?.Invoke(null, new[] { settings })
                    ?? throw new MissingMethodException("Binary.Create");
            }

            public byte[] Write(object binary, object root)
            {
                using var stream = new MemoryStream();
                Call(binary, "Write", root.GetType(), root, stream);
                return stream.ToArray();
            }

            public object Read(object binary, Type rootType, byte[] payload)
            {
                return Call(binary, "Read", rootType, new MemoryStream(payload)) ?? throw new InvalidDataException("the root read back as null");
            }

            private object? Call(object binary, string method, Type rootType, params object[] arguments)
            {
                var generic = Serializer("Apex.Serialization.IBinary").GetMethods().Single(x => x.Name == method && x.IsGenericMethodDefinition && x.GetParameters().Length == arguments.Length);
                try
                {
                    return generic.MakeGenericMethod(rootType).Invoke(binary, arguments);
                }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    throw e.InnerException;
                }
            }
        }

        private static readonly Lazy<(string Declaring, string Subclass)> Emitted = new Lazy<(string, string)>(() =>
        {
            var declaring = Emit("ProcessesWithDifferentAssembliesLoaded.Declaring", module =>
            {
                var shared = module.DefineType("Shared.Class", TypeAttributes.Public);
                shared.DefineField("Tag", typeof(int), FieldAttributes.Public);
                shared.DefineField("A", typeof(int), FieldAttributes.Public);
                shared.DefineDefaultConstructor(MethodAttributes.Public);
                shared.CreateType();

                foreach (var (name, held) in new[] { ("Shared.HoldsOne", (Type)shared), ("Shared.HoldsAnArray", shared.MakeArrayType()) })
                {
                    var holder = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Sealed);
                    holder.DefineField("E", typeof(int[]), FieldAttributes.Public);
                    holder.DefineField("First", typeof(object), FieldAttributes.Public);
                    holder.DefineField("V", held, FieldAttributes.Public);
                    holder.DefineField("W", typeof(int[]), FieldAttributes.Public);
                    holder.DefineDefaultConstructor(MethodAttributes.Public);
                    holder.CreateType();

                    var root = module.DefineType(name + "Root", TypeAttributes.Public | TypeAttributes.Sealed);
                    root.DefineField("M", holder, FieldAttributes.Public);
                    root.DefineDefaultConstructor(MethodAttributes.Public);
                    root.CreateType();
                }
            });

            var forEmitting = new AssemblyLoadContext("emitting the subclass", isCollectible: true);
            var sharedClass = forEmitting.LoadFromAssemblyPath(declaring).GetType("Shared.Class", true) ?? throw new TypeLoadException();
            var subclass = Emit("ProcessesWithDifferentAssembliesLoaded.Subclass", module =>
            {
                var late = module.DefineType("Late.Subclass", TypeAttributes.Public, sharedClass);
                late.DefineField("Own", typeof(int), FieldAttributes.Public);
                late.DefineDefaultConstructor(MethodAttributes.Public);
                late.CreateType();
            });
            forEmitting.Unload();
            return (declaring, subclass);
        });

        private static string Emit(string name, Action<ModuleBuilder> define)
        {
            var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            define(builder.DefineDynamicModule(name));
            var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            builder.Save(path);
            return path;
        }

        private static readonly Lazy<StandInProcess> WithoutTheSubclass = new Lazy<StandInProcess>(() => new StandInProcess("without the subclass", false));

        private static readonly Lazy<StandInProcess> WithTheSubclass = new Lazy<StandInProcess>(() => new StandInProcess("with the subclass", true));

        [Theory]
        [InlineData(false, "Shared.HoldsOneRoot", true, 0, 1, 5, 3)]
        [InlineData(true, "Shared.HoldsOneRoot", true, 0, 5, 0, 1)]
        [InlineData(false, "Shared.HoldsOneRoot", true, 10, 1, 5, 3)]
        [InlineData(true, "Shared.HoldsOneRoot", true, 10, 5, 0, 1)]
        [InlineData(false, "Shared.HoldsOneRoot", false, 10, 1, 5, 3)]
        [InlineData(true, "Shared.HoldsOneRoot", false, 10, 5, 0, 1)]
        [InlineData(false, "Shared.HoldsAnArrayRoot", true, 0, 1, 5, 3)]
        [InlineData(true, "Shared.HoldsAnArrayRoot", true, 0, 5, 0, 1)]
        public void AnInstanceOfExactlyASharedClassReadsBackTheSameInAProcessThatDiffersInHavingLoadedASubclassOfIt(
            bool writerHasTheSubclass, string rootType, bool versionIds, int inliningDepth, int a, int tag, int length)
        {
            WithTheSubclass.Value.TakesTheSharedClassForOneNothingDerivesFrom().Should().BeFalse("the rows need one stand-in process that counts the subclass");
            WithoutTheSubclass.Value.TakesTheSharedClassForOneNothingDerivesFrom().Should().BeTrue("the rows need one stand-in process that doesn't count the subclass");
            var writer = writerHasTheSubclass ? WithTheSubclass.Value : WithoutTheSubclass.Value;
            var reader = writerHasTheSubclass ? WithoutTheSubclass.Value : WithTheSubclass.Value;
            var written = Build(writer, rootType, a, tag, length);
            var payload = writer.Write(writer.Binary(versionIds, inliningDepth), written);

            var read = reader.Read(reader.Binary(versionIds, inliningDepth), reader.Declared(rootType), payload);

            Shown(read).Should().Be(Shown(written));
        }

        private static object Build(StandInProcess process, string rootType, int a, int tag, int length)
        {
            object Shared(int valueOfA, int valueOfTag) => With(process.Declared("Shared.Class"), ("A", valueOfA), ("Tag", valueOfTag));
            var holderType = process.Declared(rootType[..^"Root".Length]);
            var held = holderType.GetField("V")?.FieldType ?? throw new MissingFieldException(rootType, "V");
            object value = Shared(a, tag);
            if (held.IsArray)
            {
                var array = Array.CreateInstance(process.Declared("Shared.Class"), 1);
                array.SetValue(value, 0);
                value = array;
            }

            var holder = With(holderType, ("E", new[] { 4, 4, 4 }), ("First", Shared(8, 7)), ("V", value), ("W", Enumerable.Repeat(9, length).ToArray()));
            return With(process.Declared(rootType), ("M", holder));
        }

        private static object With(Type type, params (string Field, object Value)[] fields)
        {
            var instance = Activator.CreateInstance(type) ?? throw new TypeLoadException(type.FullName);
            foreach (var (field, value) in fields)
            {
                (type.GetField(field) ?? throw new MissingFieldException(type.FullName, field)).SetValue(instance, value);
            }

            return instance;
        }

        private static string Shown(object? value)
        {
            return value switch
            {
                null => "null",
                int number => number.ToString(),
                IEnumerable items => $"[{string.Join(",", items.Cast<object?>().Select(Shown))}]",
                _ => $"{value.GetType().FullName}({string.Join(",", value.GetType().GetFields().OrderBy(x => x.Name).Select(x => $"{x.Name}={Shown(x.GetValue(value))}"))})",
            };
        }
    }
}
