using System;
using System.Collections.Generic;
using System.Linq;
using Apex.Serialization.Extensions;
using FluentAssertions;
using Xunit;

namespace Apex.Serialization.Tests
{
    public class ConstructorReadPathTests : AbstractSerializerTestBase
    {
        public static Type[] SerializableTypes()
        {
            return new[] { typeof(List<>) };
        }

        public class ValueBase
        {
            public int BaseValue;
        }

        public sealed class OverABase : ValueBase
        {
            public int Own;

            public OverABase(int own)
            {
                Own = own;
            }
        }

        public class NodeBase
        {
            public object? Back;
        }

        public class NodeMiddle : NodeBase
        {
        }

        public sealed class Node : NodeMiddle
        {
            public int Id;
        }

        public sealed class NodeOwner
        {
            public Node Node;
            public int Number;

            public NodeOwner(Node node, int number)
            {
                Node = node;
                Number = number;
            }
        }

        public sealed class Bag<T>
        {
            [NonSerialized]
            public T[] Items = Array.Empty<T>();
        }

        public sealed class Member
        {
            public Team? Team;
            public int Id;
        }

        public sealed class Team
        {
            public Bag<Member> Members;
            public int Number;

            public Team(Bag<Member> members, int number)
            {
                Members = members;
                Number = number;
            }
        }

        public struct Handle
        {
            private static readonly List<object?> Targets = new List<object?>();

            public int Index;

            public static Handle To(object? target)
            {
                lock (Targets)
                {
                    Targets.Add(target);
                    return new Handle { Index = Targets.Count - 1 };
                }
            }

            public object? Target
            {
                get
                {
                    lock (Targets)
                    {
                        return Targets[Index];
                    }
                }
                set
                {
                    lock (Targets)
                    {
                        Targets[Index] = value;
                    }
                }
            }
        }

        public struct HandleSlot
        {
            public Handle Handle;
        }

        public sealed class HandleOwner
        {
            public HandleSlot Slot;
            public int Number;

            public HandleOwner(HandleSlot slot, int number)
            {
                Slot = slot;
                Number = number;
            }
        }

        [Immutable]
        public sealed class ImmutableHandleOwner
        {
            public readonly Handle Handle;
            public readonly int Number;

            public ImmutableHandleOwner(Handle handle, int number)
            {
                Handle = handle;
                Number = number;
            }
        }

        public sealed class Ring
        {
            public List<Ring> Others;
            public int Id;

            public Ring(List<Ring> others, int id)
            {
                Others = others;
                Id = id;
            }
        }

        public class HiddenBase
        {
            public int Value;
        }

        public sealed class HidesABaseClassField : HiddenBase
        {
            public new int Value;

            public HidesABaseClassField(int value, int baseValue)
            {
                Value = value;
                base.Value = baseValue;
            }
        }

        public sealed class ArrayOf<T>
        {
            public T[] Items;
            public int Count;

            public ArrayOf(T[] items, int count)
            {
                Items = items;
                Count = count;
            }
        }

        public ConstructorReadPathTests()
        {
            _modifySettings = settings =>
            {
                settings.RegisterCustomSerializer(typeof(Bag<>), typeof(ConstructorReadPathTests), nameof(WriteBag), nameof(ReadBag));
                settings.RegisterCustomInstantiator(typeof(Bag<>), typeof(ConstructorReadPathTests), nameof(CreateBag));
                settings.RegisterCustomSerializer<Handle>((handle, writer) => writer.WriteObject(handle.Target), (_, _) => { });
                settings.RegisterCustomInstantiator<Handle>(reader => Handle.To(reader.ReadObject<object?>()));
            };
        }

        private static void WriteBag<T>(Bag<T> bag, IBinaryWriter writer)
        {
            writer.Write(bag.Items.Length);
            foreach (var item in bag.Items)
            {
                writer.WriteObject(item);
            }
        }

        private static void ReadBag<T>(Bag<T> bag, IBinaryReader reader)
        {
            bag.Items = new T[reader.Read<int>()];
            for (var i = 0; i < bag.Items.Length; ++i)
            {
                bag.Items[i] = reader.ReadObject<T>();
            }
        }

        private static Bag<T> CreateBag<T>(IBinaryReader reader)
        {
            return new Bag<T>();
        }

        [Fact]
        public void AClassBuiltByItsConstructorKeepsItsBaseClassField()
        {
            RoundTrip(new[] { new OverABase(6) { BaseValue = 5 }, new OverABase(8) { BaseValue = 7 } });
        }

        [Fact]
        public void AHolderItsMembersBaseClassRefersToReadsBackAsThatHolder()
        {
            var owner = new NodeOwner(new Node { Id = 5 }, 6);
            owner.Node.Back = owner;

            RoundTrip(owner, (_, read) =>
            {
                (read.Node.Id, read.Number).Should().Be((5, 6));
                read.Node.Back.Should().BeSameAs(read);
            }, InGraphMode);
        }

        [Fact]
        public void AHolderAnItemOfItsCustomSerializedCollectionRefersToReadsBackAsThatHolder()
        {
            var team = new Team(new Bag<Member> { Items = new[] { new Member { Id = 5 } } }, 6);
            team.Members.Items[0].Team = team;

            RoundTrip(team, (_, read) =>
            {
                (read.Members.Items[0].Id, read.Number).Should().Be((5, 6));
                read.Members.Items[0].Team.Should().BeSameAs(read);
            }, InGraphMode);
        }

        [Fact]
        public void AHolderItsCustomSerializedValueRefersToReadsBackAsThatHolder()
        {
            var owner = new HandleOwner(new HandleSlot { Handle = Handle.To(null) }, 6);
            owner.Slot.Handle.Target = owner;

            RoundTrip(owner, (_, read) =>
            {
                read.Number.Should().Be(6);
                read.Slot.Handle.Target.Should().BeSameAs(read);
            }, InGraphMode);
        }

        [Fact]
        public void AnImmutableHolderItsCustomSerializedValueRefersToReadsBackAsThatHolder()
        {
            var handle = Handle.To(null);
            var owner = new ImmutableHandleOwner(handle, 6);
            handle.Target = owner;

            RoundTrip(owner, (_, read) =>
            {
                read.Number.Should().Be(6);
                read.Handle.Target.Should().BeSameAs(read);
            }, InGraphMode);
        }

        [Fact]
        public void AnObjectHeldInItsOwnListReadsBackAsThatObject()
        {
            var ring = new Ring(new List<Ring>(), 6);
            ring.Others.Add(ring);

            RoundTrip(ring, (_, read) =>
            {
                read.Id.Should().Be(6);
                read.Others[0].Should().BeSameAs(read);
            }, InGraphMode);
        }

        [Fact]
        public void AClassWhoseFieldHidesABaseClassFieldReadsBackBoth()
        {
            RoundTrip(new[] { new HidesABaseClassField(6, 5), new HidesABaseClassField(8, 7) },
                (_, read) => read.Select(x => (((HiddenBase)x).Value, x.Value)).Should().Equal((5, 6), (7, 8)));
        }

        [Fact]
        public void AGenericClassWhoseConstructorTakesAnArrayOfItsTypeParameterReadsBack()
        {
            RoundTrip(new[] { new ArrayOf<long>(new long[] { 7, 8, 9 }, 3), new ArrayOf<long>(new long[] { 1 }, 1) });
        }

        private static bool InGraphMode(Settings settings)
        {
            return settings.SerializationMode == Mode.Graph;
        }
    }
}
