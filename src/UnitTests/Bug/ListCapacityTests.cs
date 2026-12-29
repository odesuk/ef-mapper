using System.Collections;

namespace EFMapper.UnitTests.Bug;

// A new List<T> destination gets its capacity at once. Content, instance and errors stay as before.
// The sizes are 5 and 10 because a list that grows item by item ends at 8 and 16.
public class ListCapacityTests
{
    public class Item
    {
        public int I { get; set; }
    }

    public class ItemDto
    {
        public int I { get; set; }
    }

    public class Holder<T>
    {
        public T V { get; set; }
    }

    public class Result<T>
    {
        public T V { get; set; }
    }

    static readonly int[] Ten = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
    static readonly int[] Five = [0, 1, 2, 3, 4];

    static IMapper Create(Action<IMapperConfigurationExpression> configure) => new MapperConfiguration(configure).CreateMapper();

    static IMapper Items() => Create(c => c.CreateMap<Item, ItemDto>());

    static List<Item> ItemList(int count) => Enumerable.Range(0, count).Select(i => new Item { I = i }).ToList();

    static void ShouldBeFull(List<int> list, int[] expected, int capacity)
    {
        list.ShouldBe(expected);
        list.Capacity.ShouldBe(capacity);
    }

    static void ShouldBeFull(List<ItemDto> list, int[] expected, int capacity)
    {
        list.Select(d => d.I).ShouldBe(expected);
        list.Capacity.ShouldBe(capacity);
    }

    [Fact]
    public void A_root_list_has_the_capacity_of_its_source()
    {
        var mapper = Items();
        var ints = Ten.ToList();
        ShouldBeFull(mapper.Map<List<int>>(ints), Ten, 10);
        ShouldBeFull(mapper.Map<List<int>, List<int>>(ints), Ten, 10);
        ShouldBeFull(mapper.Map<List<int>>((object)Ten), Ten, 10);
        ShouldBeFull(mapper.Map<int[], List<int>>(Ten), Ten, 10);
        ShouldBeFull(mapper.Map<List<ItemDto>>(ItemList(10)), Ten, 10);
        ShouldBeFull(mapper.Map<List<Item>, List<ItemDto>>(ItemList(10)), Ten, 10);
        ShouldBeFull(mapper.Map<List<ItemDto>>((object)ItemList(10).ToArray()), Ten, 10);
        ShouldBeFull(mapper.Map<Item[], List<ItemDto>>(ItemList(10).ToArray()), Ten, 10);
    }

    static TDestination Member<TSource, TDestination>(TSource value, int? maxDepth = null) => Create(c =>
    {
        c.CreateMap<Item, ItemDto>();
        var map = c.CreateMap<Holder<TSource>, Result<TDestination>>();
        if (maxDepth != null)
        {
            map.MaxDepth(maxDepth.Value);
        }
    }).Map<Result<TDestination>>(new Holder<TSource> { V = value }).V;

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public void A_list_member_has_the_capacity_of_its_source(int? maxDepth)
    {
        ShouldBeFull(Member<List<int>, List<int>>(Ten.ToList(), maxDepth), Ten, 10);
        ShouldBeFull(Member<int[], List<int>>(Ten, maxDepth), Ten, 10);
        ShouldBeFull(Member<List<Item>, List<ItemDto>>(ItemList(10), maxDepth), Ten, 10);
        ShouldBeFull(Member<Item[], List<ItemDto>>(ItemList(10).ToArray(), maxDepth), Ten, 10);
    }

    [Fact]
    public void A_list_member_over_MaxDepth_reserves_nothing()
    {
        ShouldBeFull(Member<List<int>, List<int>>(Ten.ToList(), 1), [], 0);
        ShouldBeFull(Member<List<Item>, List<ItemDto>>(ItemList(10), 1), [], 0);
    }

    public class Node
    {
        public List<Node> Kids { get; set; }
    }

    public class NodeDto
    {
        public List<NodeDto> Kids { get; set; }
    }

    static Node Tree(int levels) => new() { Kids = levels == 0 ? [] : Enumerable.Range(0, 5).Select(_ => Tree(levels - 1)).ToList() };

    [Fact]
    public void A_recursive_list_at_the_limit_reserves_nothing()
    {
        var root = Create(c => c.CreateMap<Node, NodeDto>().MaxDepth(3)).Map<NodeDto>(Tree(4));
        (root.Kids.Count, root.Kids.Capacity).ShouldBe((5, 5));
        var second = root.Kids[4];
        (second.Kids.Count, second.Kids.Capacity).ShouldBe((5, 5));
        var third = second.Kids[4];
        (third.Kids.Count, third.Kids.Capacity).ShouldBe((0, 0));
    }

    public class OwnAddList : List<ItemDto>, ICollection<ItemDto>
    {
        void ICollection<ItemDto>.Add(ItemDto item) => Add(item);
    }

    public class OwnAddResult
    {
        public List<ItemDto> V { get; } = new OwnAddList();
    }

    // A member declared as List<T>, a root call takes the runtime type of the destination.
    public class ReversedItems : List<Item>
    {
        public new IEnumerator<Item> GetEnumerator()
        {
            for (int i = Count - 1; i >= 0; i--)
            {
                yield return this[i];
            }
        }
    }

    [Fact]
    public void A_subclass_source_of_mapped_items_is_read_through_its_own_GetEnumerator()
    {
        var source = new ReversedItems();
        source.AddRange(ItemList(5));
        ShouldBeFull(Items().Map<List<ItemDto>>(source), [4, 3, 2, 1, 0], 8);
    }

    [Fact]
    public void A_subclass_destination_of_mapped_items_grows_as_before() => ShouldBeFull(Create(c =>
    {
        c.CreateMap<Item, ItemDto>();
        c.CreateMap<Holder<List<Item>>, OwnAddResult>();
    }).Map<OwnAddResult>(new Holder<List<Item>> { V = ItemList(5) }).V, Five, 8);

    [Fact]
    public void An_existing_destination_of_mapped_items_keeps_its_instance()
    {
        var existing = new List<ItemDto>(1) { new() { I = 99 } };
        var result = Items().Map(ItemList(10), existing);
        result.ShouldBeSameAs(existing);
        existing.Select(d => d.I).ShouldBe(Ten);
    }

    [Fact]
    public void A_list_of_mapped_items_mapped_into_itself_ends_empty()
    {
        var list = ItemList(5);
        Create(c => c.CreateMap<Item, Item>()).Map(list, list).ShouldBeSameAs(list);
        list.Count.ShouldBe(0);
    }

    [Fact]
    public void Items_of_the_same_type_with_a_map_are_mapped_not_copied()
    {
        var source = ItemList(5);
        var result = Create(c => c.CreateMap<Item, Item>()).Map<List<Item>>(source);
        result.Select(i => i.I).ShouldBe(Five);
        result.Zip(source).ShouldAllBe(pair => !ReferenceEquals(pair.First, pair.Second));
    }

    public struct Numbers : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator() => Enumerable.Range(0, 5).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    static IEnumerable<int> Lazy()
    {
        for (int i = 0; i < 5; i++)
        {
            yield return i;
        }
    }

    [Fact]
    public void Other_sources_grow_as_before()
    {
        ShouldBeFull(Member<ArrayList, List<int>>(new ArrayList(Five)), Five, 8);
        ShouldBeFull(Member<Numbers, List<int>>(new Numbers()), Five, 8);
        ShouldBeFull(Member<IEnumerable<int>, List<int>>(Lazy()), Five, 8);
    }

    [Fact]
    public void A_covariant_array_is_read_item_by_item()
    {
        object[] strings = new string[] { "a", "b", "c", "d", "e" };
        var objects = Member<object[], List<object>>(strings);
        objects.ShouldBe(["a", "b", "c", "d", "e"]);
        objects.Capacity.ShouldBe(8);
        var numbers = (int[])(object)new uint[] { uint.MaxValue, 1, 2, 3, 4 };
        ShouldBeFull(Member<int[], List<int>>(numbers), [-1, 1, 2, 3, 4], 8);
    }

    [Fact]
    public void A_list_behind_an_interface_has_the_capacity_of_its_source()
    {
        ShouldBeFull(Member<IEnumerable<int>, List<int>>(Ten.ToList()), Ten, 10);
        ShouldBeFull(Member<IEnumerable<Item>, List<ItemDto>>(ItemList(10)), Ten, 10);
    }

    public class Counted<T>(T value)
    {
        int _reads;
        public T V
        {
            get
            {
                _reads++;
                return value;
            }
        }
        public int Reads() => _reads;
    }

    [Fact]
    public void A_source_getter_runs_once()
    {
        var mapper = Create(c =>
        {
            c.CreateMap<Item, ItemDto>();
            c.CreateMap<Counted<List<int>>, Result<List<int>>>();
            c.CreateMap<Counted<List<Item>>, Result<List<ItemDto>>>();
        });
        var ints = new Counted<List<int>>(Ten.ToList());
        var items = new Counted<List<Item>>(ItemList(10));
        ShouldBeFull(mapper.Map<Result<List<int>>>(ints).V, Ten, 10);
        ShouldBeFull(mapper.Map<Result<List<ItemDto>>>(items).V, Ten, 10);
        (ints.Reads(), items.Reads()).ShouldBe((1, 1));
    }

    [Fact]
    public void A_mapped_list_above_the_reserve_limit_has_all_items() =>
        ShouldBeFull(Items().Map<List<ItemDto>>(ItemList(1025)), Enumerable.Range(0, 1025).ToArray(), 2048);

    public class Cycle
    {
        public List<object> Items { get; set; }
    }

    public class CycleDto
    {
        public List<CycleDto> Items { get; set; }
    }

    // A cycle that the configuration cannot see, so only the stack check stops it, with one list per level.
    [Fact]
    public void A_hidden_cycle_stops_at_the_stack_check_with_little_memory()
    {
        var mapper = Create(c => c.CreateMap<Cycle, CycleDto>());
        var source = new Cycle { Items = [.. new object[100_000]] };
        source.Items[0] = source;
        Exception error = null;
        long allocated = 0;
        var thread = new Thread(() =>
        {
            // the first run compiles the plan
            for (int run = 0; run < 2; run++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    mapper.Map<CycleDto>(source);
                    error = null;
                }
                catch (Exception e)
                {
                    error = e;
                }
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        error.ShouldNotBeNull();
        error.GetBaseException().ShouldBeOfType<InsufficientExecutionStackException>();
        allocated.ShouldBeLessThan(32 * 1024 * 1024);
    }

    public class Bad
    {
        public string S => throw new FormatException();
    }

    public class BadDto
    {
        public string S { get; set; }
    }

    [Fact]
    public void A_list_whose_first_item_throws_fails_as_before()
    {
        var mapper = Create(c => c.CreateMap<Bad, BadDto>());
        var types = new List<string>();
        for (var e = Should.Throw<Exception>(() => mapper.Map<List<BadDto>>(new List<Bad> { new(), new() })); e != null; e = e.InnerException)
        {
            types.Add(e.GetType().Name);
        }
        string.Join(" > ", types).ShouldBe("EFMapperMappingException > EFMapperMappingException > FormatException");
    }
}
