namespace EFMapper.UnitTests.Bug;

// The depth limit (CVE-2026-32933, CVE-2026-128081, CVE-2026-128082) stops recursion through deep and shared input.
// A map that cannot recurse may run without its counter; these tests pin what must not change with that.
public class DepthElisionTests
{
    static MapperConfiguration Configure(Action<IMapperConfigurationExpression> configure) => new(configure);

    static IMapper Create(Action<IMapperConfigurationExpression> configure) => Configure(configure).CreateMapper();

    static int Levels<T>(T node, Func<T, T> next) where T : class
    {
        int levels = 0;
        for (; node != null; node = next(node))
        {
            levels++;
        }
        return levels;
    }

    // a, b. collections below MaxDepth(1)

    public class Collections
    {
        public List<int> List { get; set; }
        public int[] Array { get; set; }
        public Dictionary<string, int> Dictionary { get; set; }
        public HashSet<int> Set { get; set; }
        public List<int> Numbers { get; set; }
        public List<int> CtorList { get; set; }
    }

    public class CollectionsDto
    {
        public CollectionsDto(List<int> ctorList) => CtorList = ctorList;
        public List<int> CtorList { get; }
        public List<int> List { get; set; }
        public int[] Array { get; set; }
        public Dictionary<string, int> Dictionary { get; set; }
        public HashSet<int> Set { get; set; }
        public List<int> Resolved { get; set; }
    }

    static Collections FilledCollections() => new()
    {
        List = [1, 2],
        Array = [1, 2],
        Dictionary = new() { ["a"] = 1 },
        Set = [1, 2],
        Numbers = [1, 2],
        CtorList = [1, 2]
    };

    static IMapper CollectionsMapper() => Create(cfg => cfg.CreateMap<Collections, CollectionsDto>().MaxDepth(1)
        .ForMember(d => d.Resolved, o => o.MapFrom(s => s.Numbers.Select(n => n * 2).ToList())));

    [Fact]
    public void MaxDepth_1_keeps_non_array_collections_empty()
    {
        var result = CollectionsMapper().Map<CollectionsDto>(FilledCollections());
        result.List.ShouldBeEmpty();
        result.Array.ShouldBe([1, 2]);
        result.Dictionary.ShouldBeEmpty();
        result.Set.ShouldBeEmpty();
        result.Resolved.ShouldBeEmpty();
        result.CtorList.ShouldBeEmpty();
    }

    [Fact]
    public void MaxDepth_1_clears_the_filled_collections_of_an_existing_destination()
    {
        List<int> list = [7], resolved = [7], ctorList = [7];
        var dictionary = new Dictionary<string, int> { ["z"] = 7 };
        HashSet<int> set = [7];
        var destination = new CollectionsDto(ctorList) { List = list, Array = [7], Dictionary = dictionary, Set = set, Resolved = resolved };
        var result = CollectionsMapper().Map(FilledCollections(), destination);
        result.ShouldBeSameAs(destination);
        result.List.ShouldBeSameAs(list);
        list.ShouldBeEmpty();
        result.Dictionary.ShouldBeSameAs(dictionary);
        dictionary.ShouldBeEmpty();
        result.Set.ShouldBeSameAs(set);
        set.ShouldBeEmpty();
        result.Resolved.ShouldBeSameAs(resolved);
        resolved.ShouldBeEmpty();
        result.Array.ShouldBe([1, 2]);
        result.CtorList.ShouldBeSameAs(ctorList);
        ctorList.ShouldBeEmpty();
    }

    public class PathSource
    {
        public List<int> Items { get; set; }
    }

    public class DerivedPathSource : PathSource
    {
    }

    public class PathHolder
    {
        public List<int> Items { get; set; }
    }

    public class PathTarget
    {
        public PathHolder Holder { get; set; }
    }

    public class DerivedPathTarget : PathTarget
    {
    }

    public class Node
    {
        public Node Next { get; set; }
    }

    public class NodeDto
    {
        public NodeDto Next { get; set; }
    }

    static Node NodeChain(int length)
    {
        Node node = null;
        for (int i = 0; i < length; i++)
        {
            node = new Node { Next = node };
        }
        return node;
    }

    // a, g. a ForPath that a derived map inherits counts against the base map, beside a recursive map
    [Fact]
    public void An_inherited_ForPath_list_beside_a_recursive_map()
    {
        var mapper = Create(cfg =>
        {
            cfg.CreateMap<PathSource, PathTarget>().MaxDepth(1).ForPath(d => d.Holder.Items, o => o.MapFrom(s => s.Items));
            cfg.CreateMap<DerivedPathSource, DerivedPathTarget>().IncludeBase<PathSource, PathTarget>();
            cfg.CreateMap<Node, NodeDto>().MaxDepth(5);
        });
        mapper.Map<DerivedPathTarget>(new DerivedPathSource { Items = [1, 2] }).Holder.Items.ShouldBe([1, 2]);
        mapper.Map<PathTarget>(new PathSource { Items = [1, 2] }).Holder.Items.ShouldBeEmpty();
        Levels(mapper.Map<NodeDto>(NodeChain(100)), n => n.Next).ShouldBe(5);
    }

    // c. a skipped list is not enumerated

    public class Lazy
    {
        int _enumerations;

        public IEnumerable<int> Items
        {
            get
            {
                return Read();
                IEnumerable<int> Read()
                {
                    _enumerations++;
                    yield return 1;
                }
            }
        }

        public int Enumerations() => _enumerations;
    }

    public class LazyDto
    {
        public List<int> Items { get; set; }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public void A_lazy_source_is_enumerated_only_above_MaxDepth_1(int maxDepth, int enumerations)
    {
        var mapper = Create(cfg => cfg.CreateMap<Lazy, LazyDto>().MaxDepth(maxDepth));
        var source = new Lazy();
        mapper.Map<LazyDto>(source).Items.Count.ShouldBe(enumerations);
        source.Enumerations().ShouldBe(enumerations);
    }

    // d. recursion that the cycle check does not see

    public class DictionaryNode
    {
        public Dictionary<string, DictionaryNode> Children { get; set; }
    }

    public class DictionaryNodeDto
    {
        public Dictionary<string, DictionaryNodeDto> Children { get; set; }
    }

    public class GroupNode
    {
        public List<List<GroupNode>> Groups { get; set; }
    }

    public class GroupNodeDto
    {
        public List<List<GroupNodeDto>> Groups { get; set; }
    }

    [Fact]
    public void Recursion_through_a_dictionary_member_stops_at_the_exact_depth()
    {
        var mapper = Create(cfg => cfg.CreateMap<DictionaryNode, DictionaryNodeDto>().MaxDepth(5));
        var source = new DictionaryNode { Children = [] };
        for (int i = 1; i < 100; i++)
        {
            source = new DictionaryNode { Children = new() { ["a"] = source } };
        }
        Levels(mapper.Map<DictionaryNodeDto>(source), n => n.Children.Values.SingleOrDefault()).ShouldBe(5);
    }

    [Fact]
    public void Recursion_through_a_nested_list_member_stops_at_the_exact_depth()
    {
        var mapper = Create(cfg => cfg.CreateMap<GroupNode, GroupNodeDto>().MaxDepth(5));
        var source = new GroupNode { Groups = [] };
        for (int i = 1; i < 100; i++)
        {
            source = new GroupNode { Groups = [[source]] };
        }
        Levels(mapper.Map<GroupNodeDto>(source), n => n.Groups.SingleOrDefault()?.SingleOrDefault()).ShouldBe(5);
    }

    // e. a nested map without MaxDepth uses the context of the map above it

    public class Outer
    {
        public Inner Child { get; set; }
    }

    public class OuterDto
    {
        public InnerDto Child { get; set; }
    }

    public class Inner
    {
        public int Value { get; set; }
    }

    public class InnerDto
    {
        public int Value { get; set; }
        public bool HasCache { get; set; }
    }

    [Fact]
    public void A_nested_AfterMap_gets_a_usable_context_below_a_map_with_MaxDepth()
    {
        var mapper = Create(cfg =>
        {
            cfg.CreateMap<Outer, OuterDto>().MaxDepth(5);
            // InstanceCache throws on the shared context of a call without options
            cfg.CreateMap<Inner, InnerDto>().ForMember(d => d.HasCache, o => o.Ignore())
                .AfterMap((source, destination, context) => destination.HasCache = context.InstanceCache != null);
        });
        mapper.Map<OuterDto>(new Outer { Child = new Inner { Value = 3 } }).Child.HasCache.ShouldBeTrue();
    }

    // f. a list in a member typed as object, then a root call for the same list types

    public class Box
    {
        public object Value { get; set; }
    }

    public class BoxDto
    {
        public List<int> Value { get; set; }
    }

    // A record of the present result, not of wanted behaviour. The root call must never return an empty list.
    [Fact]
    public void Records_the_root_list_call_after_a_list_in_an_object_member()
    {
        var mapper = Create(cfg => cfg.CreateMap<Box, BoxDto>().MaxDepth(1));
        mapper.Map<BoxDto>(new Box { Value = new List<int> { 1, 2 } }).Value.ShouldBeEmpty();
        Should.Throw<EFMapperMappingException>(() => mapper.Map<List<int>>((object)new List<int> { 1, 2 }))
            .InnerException.ShouldBeOfType<InvalidOperationException>();
    }

    // h. user code keeps context.Mapper and starts a recursion that only the counter of the inner map stops

    public class Keeper
    {
        public IRuntimeMapper Mapper { get; set; }
    }

    public class Fork
    {
        public Fork Left { get; set; }
        public Fork Right { get; set; }
    }

    public class ForkDto
    {
        public ForkDto Left { get; set; }
        public ForkDto Right { get; set; }
    }

    public class ForkHolder
    {
        public int Mark { get; set; }
        public Fork Root { get; set; }
    }

    public class ForkHolderDto
    {
        public int Mark { get; set; }
        public ForkDto Root { get; set; }
    }

    public class KeepingResolver(Keeper keeper) : IValueResolver<ForkHolder, ForkHolderDto, int>
    {
        public int Resolve(ForkHolder source, ForkHolderDto destination, int destMember, ResolutionContext context)
        {
            keeper.Mapper = context.Mapper;
            return source.Mark;
        }
    }

    static IMapper KeeperMapper(string takenBy)
    {
        var keeper = new Keeper();
        return Create(cfg =>
        {
            var outer = cfg.CreateMap<ForkHolder, ForkHolderDto>().MaxDepth(1);
            switch (takenBy)
            {
                case "BeforeMap":
                    outer.BeforeMap((source, destination, context) => keeper.Mapper = context.Mapper);
                    break;
                case "class resolver":
                    outer.ForMember(d => d.Mark, o => o.MapFrom(new KeepingResolver(keeper)));
                    break;
                case "precondition":
                    outer.ForMember(d => d.Mark, o => o.PreCondition((source, context) =>
                    {
                        keeper.Mapper = context.Mapper;
                        return true;
                    }));
                    break;
            }
            cfg.CreateMap<Fork, ForkDto>().MaxDepth(5)
                .ForMember(d => d.Left, o => o.MapFrom((source, destination) => source.Left == null ? null : keeper.Mapper.Map<ForkDto>(source.Left)))
                .ForMember(d => d.Right, o => o.MapFrom((source, destination) => source.Right == null ? null : keeper.Mapper.Map<ForkDto>(source.Right)));
        });
    }

    static int Count(ForkDto node) => node == null ? 0 : 1 + Count(node.Left) + Count(node.Right);

    [Theory]
    [InlineData("BeforeMap")]
    [InlineData("class resolver")]
    [InlineData("precondition")]
    public void A_stored_context_mapper_keeps_the_exact_limit_of_an_inner_map(string takenBy)
    {
        var mapper = KeeperMapper(takenBy);

        var chain = new Fork();
        for (int i = 1; i < 100; i++)
        {
            chain = new Fork { Left = chain };
        }
        Levels(mapper.Map<ForkHolderDto>(new ForkHolder { Root = chain }).Root, n => n.Left).ShouldBe(5);

        // each node refers twice to the next one, so without the limit the 15 levels make 32767 objects
        var shared = new Fork();
        for (int i = 1; i < 15; i++)
        {
            shared = new Fork { Left = shared, Right = shared };
        }
        Count(mapper.Map<ForkHolderDto>(new ForkHolder { Root = shared }).Root).ShouldBe(31);
    }

    // i. a root list has one context for all its elements

    public class Shared
    {
        public int Value { get; set; }
    }

    public class SharedDto
    {
        public int Value { get; set; }
    }

    public class Item
    {
        public Shared Child { get; set; }
    }

    public class ItemDto
    {
        public SharedDto Child { get; set; }
    }

    [Fact]
    public void Elements_of_a_root_list_share_a_preserved_child()
    {
        var mapper = Create(cfg =>
        {
            cfg.CreateMap<Item, ItemDto>().MaxDepth(2);
            cfg.CreateMap<Shared, SharedDto>().PreserveReferences();
        });
        var child = new Shared();
        var result = mapper.Map<List<ItemDto>>(new List<Item> { new() { Child = child }, new() { Child = child } });
        result[1].Child.ShouldBeSameAs(result[0].Child);
    }
}
