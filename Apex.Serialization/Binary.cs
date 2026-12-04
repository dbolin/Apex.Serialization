using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Apex.Serialization.Extensions;
using Apex.Serialization.Internal;
using Apex.Serialization.Internal.Reflection;

namespace Apex.Serialization
{
    internal static class WriteMethods<T, TStream, TSettingGen>
        where TStream : struct, IBinaryStream
    {
        public delegate void WriteSealed(T obj, ref TStream stream, Binary<TStream, TSettingGen> binary);

        public static WriteSealed? Method;
        public static int VersionUniqueId;
    }

    internal static class ReadMethods<T, TStream, TSettingGen>
        where TStream : struct, IBinaryStream
    {
        public delegate T ReadSealed(ref TStream stream, Binary<TStream, TSettingGen> binary);

        public static ReadSealed? Method;
    }

    internal sealed partial class Binary<TStream, TSettingGen> : ISerializer, IBinary where TStream : struct, IBinaryStream
    {
        public delegate void WriteObject(object obj, ref TStream stream, Binary<TStream, TSettingGen> binary);
        public delegate object ReadObject(ref TStream stream, Binary<TStream, TSettingGen> binary);

        public ImmutableSettings Settings { get; }
        internal TStream _stream;

        internal ReferenceTable<object> LoadedObjectRefs => _loadedObjectRefs;

        private readonly DictionarySlim<object, int> _savedObjectLookup;
        private readonly ReferenceTable<object> _loadedObjectRefs;

        private readonly List<object> _internedObjects = new List<object>();

        /// <summary>
        /// Compared by reference: leaving out an object that is equal to an interned one as well would make the
        /// positions a reading serializer gives depend on how its own objects compare.
        /// </summary>
        private HashSet<object>? _internedInstances;

        /// <summary>
        /// The object whose <see cref="Intern"/> threw from the lookup (its hash code or equality threw), until
        /// that call is made again or another object is interned.  It is the last of
        /// <see cref="_internedObjects"/>, and a table still marked for rebuilding hasn't taken it, so the same
        /// call made again adds it to each such table there and then.  A table rebuilt since has it at its
        /// position.
        /// </summary>
        private object? _listedWithoutItsEntries;

        /// <summary>
        /// <see cref="_savedObjectLookup"/> and <see cref="_loadedObjectRefs"/> keep the interned objects' entries from
        /// one stream to the next, as their first entries.  <see cref="Intern"/> can run in the middle of a write or a
        /// read, where its entry lands after the stream's, so it marks each table for rebuilding from
        /// <see cref="_internedObjects"/> when the table's next stream ends: -1 here, and false in
        /// <see cref="_loadedRefsStartWithInterned"/>.  It marks them before it adds to the list or to either table,
        /// since adding to the lookup can throw once the list has grown.
        /// </summary>
        private int _internedLookupEntries = -1;
        private bool _loadedRefsStartWithInterned;

        private readonly Dictionary<Type, object> _boundarySubstitutes = new Dictionary<Type, object>();

        internal ReferenceTable<Type> LoadedTypeRefs => _loadedTypeRefs;

        private readonly DictionarySlim<Type, int> _savedTypeLookup = new DictionarySlim<Type, int>();
        private readonly ReferenceTable<Type> _loadedTypeRefs = new ReferenceTable<Type>(8);

        private readonly DictionarySlim<Type, WriteObject> VirtualWriteMethods = new DictionarySlim<Type, WriteObject>();
        private readonly DictionarySlim<Type, ReadObject> VirtualReadMethods = new DictionarySlim<Type, ReadObject>();
        private readonly DictionarySlim<Type, int> VirtualVersionUniqueIds = new DictionarySlim<Type, int>();

        private Type? _lastWriteType;
        private WriteObject? _lastWriteMethod;

        private Type? _lastReadType;
        private ReadObject? _lastReadMethod;

        /// <summary>
        /// A value of another type than its declared one is checked against the declared type before it is written or
        /// read, and the result holds for good, so each pair is checked once.  A few recent pairs are kept with their
        /// method (a few classes in turn, or one class under a few declared classes in turn, stay in them), and
        /// behind them each value type keeps the declared type it was last admitted under, in the lookup a value type
        /// that changes from one value to the next makes for its method anyway.
        /// </summary>
        private RecentUses<WriteObject> _recentWritesOfAnotherType;
        private uint _writesOfAnotherTypeNotAmongTheRecent;
        private RecentUses<ReadObject> _recentReadsOfAnotherType;
        private uint _readsOfAnotherTypeNotAmongTheRecent;
        private readonly DictionarySlim<Type, AdmittedUse<WriteObject>> _writesOfAnotherType = new DictionarySlim<Type, AdmittedUse<WriteObject>>();
        private readonly DictionarySlim<Type, AdmittedUse<ReadObject>> _readsOfAnotherType = new DictionarySlim<Type, AdmittedUse<ReadObject>>();

        private const int RecentUsesKept = 4;

        /// <summary>
        /// Replacing a recent use costs more than the lookup behind them does, so replacing one each time a pair isn't
        /// among them makes more pairs in turn than are kept slower than keeping none.
        /// </summary>
        private const int MissesPerRecentUseReplaced = 8;

        [InlineArray(RecentUsesKept)]
        private struct RecentUses<TMethod>
            where TMethod : class
        {
            private AdmittedUse<TMethod> _first;
        }

        private struct AdmittedUse<TMethod>
            where TMethod : class
        {
            internal Type? Type;
            internal Type? DeclaredType;
            internal TMethod? Method;
        }

        private Type? _lastRefType;
        private int _lastRefIndex;

        private readonly TypeLookup _knownTypes = new TypeLookup();

        private readonly List<ValueTuple<Action<object, object>, object>> _deserializationHooks;

        private DictionarySlim<MethodInfo, Type[]> _methodParametersCache = new DictionarySlim<MethodInfo, Type[]>();
        private DictionarySlim<MethodInfo, Type[]> _methodGenericsCache = new DictionarySlim<MethodInfo, Type[]>();

        private readonly DictionarySlim<DelegateID, CachedDelegate> _delegateCache = new DictionarySlim<DelegateID, CachedDelegate>();
        private readonly DictionarySlim<Type, DictionarySlim<string, FoundDelegateMethod[]>> _foundDelegateMethods = new DictionarySlim<Type, DictionarySlim<string, FoundDelegateMethod[]>>();
        private nuint _stackStart;
        private nuint _stackSpan;
        private static readonly Func<object, object> _clone = CreateCloneFunc();
        private static readonly Action<Delegate, object> _setTarget = CreateSetTargetAction();

        private Type[] _parameterTypeBuffer = new Type[256];
        private Type[][] _genericTypeBuffers = new Type[][] { new Type[1], new Type[2], new Type[3], new Type[4] };

        private readonly IBinaryWriter _binaryWriter;
        private readonly IBinaryReader _binaryReader;

        private object _customContext;
        private bool _allowReadingObjectReference = true;

#pragma warning disable CS8618 // Non-nullable field is uninitialized.
        internal Binary(ImmutableSettings settings, TStream stream)
#pragma warning restore CS8618 // Non-nullable field is uninitialized.
        {
            Settings = settings;
            _binaryWriter = new BinaryWriter<TStream, TSettingGen>(this);
            _binaryReader = new BinaryReader<TStream, TSettingGen>(this);
            _stream = stream;
            if (Settings.SerializationMode == Mode.Graph)
            {
                _savedObjectLookup = new DictionarySlim<object, int>(16);
                _loadedObjectRefs = new ReferenceTable<object>(16);
            }

            if (Settings.SupportSerializationHooks)
            {
                _deserializationHooks = new List<ValueTuple<Action<object, object>, object>>();
            }
        }

        public void Write<T>(T value, Stream outputStream)
        {
            _lastRefType = null;
            _stream.WriteTo(outputStream);

            try
            {
                WriteObjectEntry(value);

                _stream.Flush();
            }
            finally
            {
                ClearWriteState();
            }
        }

        private void ClearWriteState()
        {
            if (Settings.SerializationMode == Mode.Graph)
            {
                if (_internedLookupEntries >= 0)
                {
                    _savedObjectLookup.TruncateTo(_internedLookupEntries);
                }
                else
                {
                    _savedObjectLookup.Clear();
                    foreach (var o in _internedObjects)
                    {
                        AddToTheSavedObjectLookup(o);
                    }

                    _internedLookupEntries = _savedObjectLookup.Count;
                }
            }
            _savedTypeLookup.Clear();
        }

        /// <summary>
        /// Ends the read in the catch and after the try rather than in a finally, which the JIT compiles to a separate
        /// handler called on every read.
        /// </summary>
        public T Read<T>(Stream inputStream)
        {
            T result;
            try
            {
                var stack = StackLimit.ForCurrentThread();
                _stackStart = stack.Start;
                _stackSpan = stack.Span;
                _stream.ReadFrom(inputStream);

                result = ReadRoot<T>();
                _stream.ThrowIfReadPastEnd();
            }
            catch
            {
                _deserializationHooks?.Clear();
                EndRead();
                throw;
            }

            EndRead();
            if (Settings.SupportSerializationHooks && _deserializationHooks.Count != 0)
            {
                RunDeserializationHooks();
            }

            return result;
        }

        private void EndRead()
        {
            _stackSpan = 0;
            _stream.ReleaseReadAhead();
            ClearReadState();
        }

        private void RunDeserializationHooks()
        {
            try
            {
                foreach (var a in _deserializationHooks)
                {
                    a.Item1(a.Item2, _customContext);
                }
            }
            finally
            {
                _deserializationHooks.Clear();
            }
        }

        private void ClearReadState()
        {
            if (Settings.SerializationMode == Mode.Graph)
            {
                _allowReadingObjectReference = true;
                if (_loadedRefsStartWithInterned)
                {
                    _loadedObjectRefs.TruncateTo(_internedObjects.Count);
                }
                else
                {
                    _loadedObjectRefs.Clear();
                    _loadedObjectRefs.AddRange(_internedObjects);
                    _loadedRefsStartWithInterned = true;
                }
            }
            _loadedTypeRefs.Clear();
            if (_boundarySubstitutes.Count != 0)
            {
                _boundarySubstitutes.Clear();
            }
        }

        public void Precompile(Type type)
        {
            if(type.IsGenericTypeDefinition)
            {
                throw new ArgumentException("Cannot compile for a generic type definition", nameof(type));
            }

            lock (VirtualReadMethods)
            {
                ref var readMethod = ref VirtualReadMethods.GetOrAddValueRef(type);
                if (readMethod == null)
                {
                    readMethod = DynamicCode<TStream, Binary<TStream, TSettingGen>>.GenerateReadMethod<ReadObject>(type, Settings, true, false);
                }
            }

            lock (VirtualWriteMethods)
            {
                ref var writeMethod = ref VirtualWriteMethods.GetOrAddValueRef(type);
                if (writeMethod == null)
                {
                    writeMethod = DynamicCode<TStream, Binary<TStream, TSettingGen>>.GenerateWriteMethod<WriteObject>(type, Settings, true, false);
                }
            }

            if(StaticTypeInfo.HasAnAsDeclaredVariant(type))
            {
                typeof(Binary<TStream, TSettingGen>).GetMethods().Single(x => x.IsGenericMethod && x.Name == "Precompile")
                    .MakeGenericMethod(type).Invoke(this, Array.Empty<object>());
            }
        }

        public void Precompile<T>()
        {
            ref var readMethod = ref ReadMethods<T, TStream, TSettingGen>.Method;
            readMethod = DynamicCode<TStream, Binary<TStream, TSettingGen>>.GenerateReadMethod<ReadMethods<T, TStream, TSettingGen>.ReadSealed>(typeof(T), Settings, false, false);
            ref var writeMethod = ref WriteMethods<T, TStream, TSettingGen>.Method;
            writeMethod = DynamicCode<TStream, Binary<TStream, TSettingGen>>.GenerateWriteMethod<WriteMethods<T, TStream, TSettingGen>.WriteSealed>(typeof(T), Settings, false, false);
        }

        public void Intern(object o)
        {
            if (Settings.SerializationMode != Mode.Graph)
            {
                throw new InvalidOperationException("Object interning is only supported for Graph serialization");
            }

            _internedInstances ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (_internedInstances.Add(o))
            {
                _internedLookupEntries = -1;
                _loadedRefsStartWithInterned = false;
                _internedObjects.Add(o);
            }
            else if (!ReferenceEquals(o, _listedWithoutItsEntries))
            {
                return;
            }

            _listedWithoutItsEntries = o;
            if (_internedLookupEntries < 0)
            {
                AddToTheSavedObjectLookup(o);
            }

            if (!_loadedRefsStartWithInterned)
            {
                _loadedObjectRefs.Add(o);
            }

            _listedWithoutItsEntries = null;
        }

        /// <summary>
        /// An interned object that is equal to one the lookup already holds (an object interned before it, or one
        /// the stream being written has written) leaves that one's position where it is, so a write goes on
        /// referring to it.  <see cref="_loadedObjectRefs"/> gives every interned object a position, so the lookup
        /// takes one here as well, with an entry no object is equal to.
        /// </summary>
        private void AddToTheSavedObjectLookup(object o)
        {
            ref var position = ref _savedObjectLookup.GetOrAddValueRef(o);
            if (position == 0)
            {
                position = _savedObjectLookup.Count;
            }
            else
            {
                _savedObjectLookup.GetOrAddValueRef(new object()) = _savedObjectLookup.Count;
            }
        }

        public void SetCustomHookContext<T>(T context)
            where T : class
        {
            _customContext = context;
        }

        public void SetBoundarySubstitute(Type type, object substitute)
        {
            if (Settings.SerializationMode != Mode.Graph)
            {
                throw new InvalidOperationException("Serialization boundaries are only supported for Graph serialization");
            }

            if (ReferenceEquals(substitute, null))
            {
                throw new ArgumentNullException(nameof(substitute), $"A boundary substitute for Type {type.FullName} cannot be null");
            }

            // Registrations are keyed by the marked type, so resolve through the hierarchy here rather
            // than trusting the caller's key. This makes registering under a subclass of a marked type
            // work, and turns a mistyped or unmarked key into an error instead of a silent no-op.
            var markedType = Settings.IsBoundaryType(type);
            if (markedType == null)
            {
                throw new ArgumentException($"Type {type.FullName} is not a serialization boundary. Call Settings.MarkBoundary before creating the serializer.", nameof(type));
            }

            if (!markedType.IsInstanceOfType(substitute))
            {
                throw new ArgumentException($"Boundary substitute of type {substitute.GetType().FullName} is not assignable to the marked boundary type {markedType.FullName}", nameof(substitute));
            }

            _boundarySubstitutes[markedType] = substitute;
        }

        public void SetBoundarySubstitute<T>(T substitute)
            where T : class
        {
            SetBoundarySubstitute(typeof(T), substitute);
        }

        public void Dispose()
        {
            _stream.Dispose();
        }
    }
}
