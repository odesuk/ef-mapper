using System.Collections.Concurrent;

namespace EFMapper.UnitTests.Bug;

// The plan cache in front of the plan dictionary. It must hand out the delegate that the dictionary would:
// the key is the requested pair and the runtime source and destination types, per configuration.
public class PlanCacheTests
{
    public class Source
    {
        public int Value { get; set; }
        public int Extra { get; set; }
    }

    public class Destination
    {
        public int Value { get; set; }
        public string Owner { get; set; }
    }

    public class DerivedDestination : Destination
    {
        public int Extra { get; set; }
    }

    public class OtherSource
    {
    }

    public class Marker
    {
        public string From { get; set; }
    }

    public class Holder
    {
        public object Child { get; set; }
    }

    public class HolderDto
    {
        public Destination Child { get; set; }
    }

    public class Numbered
    {
        public int Value { get; set; }
    }

    public class One : Numbered { }
    public class Two : Numbered { }
    public class Three : Numbered { }
    public class Four : Numbered { }
    public class Five : Numbered { }

    static object Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

    // Makes the dictionary throw for the one request with these runtime types, so a call that still succeeds
    // has found its plan in the cache. Returns the requested types of that request.
    static TypePair Poison(MapperConfiguration config, Type source, Type destination)
    {
        var plans = (ConcurrentDictionary<MapRequest, Lazy<Delegate>>)Field(Field(config, "_executionPlans"), "_dictionary");
        var key = plans.Keys.Where(k => k.RuntimeTypes == new TypePair(source, destination)).ShouldHaveSingleItem();
        plans[key] = new(() => throw new InvalidOperationException("the plan dictionary was used"));
        return key.RequestedTypes;
    }

    static MapperConfiguration Plain() => new(cfg =>
    {
        cfg.CreateMap<Source, Destination>();
        cfg.CreateMap<Holder, HolderDto>();
    });

    [Fact]
    public void A_warm_typed_call_does_not_use_the_dictionary()
    {
        var config = Plain();
        var mapper = config.CreateMapper();
        mapper.Map<Source, Destination>(new Source { Value = 1 }).Value.ShouldBe(1);
        Poison(config, typeof(Source), typeof(Destination)).ShouldBe(new(typeof(Source), typeof(Destination)));
        mapper.Map<Source, Destination>(new Source { Value = 2 }).Value.ShouldBe(2);
    }

    [Fact]
    public void A_warm_call_with_an_untyped_source_does_not_use_the_dictionary()
    {
        var config = Plain();
        var mapper = config.CreateMapper();
        mapper.Map<Destination>(new Source { Value = 1 }).Value.ShouldBe(1);
        Poison(config, typeof(Source), typeof(Destination)).ShouldBe(new(typeof(object), typeof(Destination)));
        mapper.Map<Destination>(new Source { Value = 2 }).Value.ShouldBe(2);
    }

    [Fact]
    public void A_warm_call_with_Type_arguments_does_not_use_the_dictionary()
    {
        var config = Plain();
        var mapper = config.CreateMapper();
        ((Destination)mapper.Map(new Source { Value = 1 }, typeof(Source), typeof(Destination))).Value.ShouldBe(1);
        Poison(config, typeof(Source), typeof(Destination)).ShouldBe(new(typeof(object), typeof(object)));
        ((Destination)mapper.Map(new Source { Value = 2 }, typeof(Source), typeof(Destination))).Value.ShouldBe(2);
    }

    [Fact]
    public void A_warm_call_with_a_null_source_does_not_use_the_dictionary()
    {
        var config = Plain();
        var mapper = config.CreateMapper();
        mapper.Map(null, typeof(Source), typeof(Destination)).ShouldBeNull();
        Poison(config, typeof(Source), typeof(Destination));
        mapper.Map(null, typeof(Source), typeof(Destination)).ShouldBeNull();
    }

    [Fact]
    public void A_warm_nested_runtime_map_does_not_use_the_dictionary()
    {
        var config = Plain();
        var mapper = config.CreateMapper();
        mapper.Map<HolderDto>(new Holder { Child = new Source { Value = 1 } }).Child.Value.ShouldBe(1);
        Poison(config, typeof(Source), typeof(Destination)).ShouldBe(new(typeof(object), typeof(Destination)));
        mapper.Map<HolderDto>(new Holder { Child = new Source { Value = 2 } }).Child.Value.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_runtime_destination_type_is_part_of_the_key(bool derivedFirst)
    {
        var mapper = new MapperConfiguration(cfg =>
        {
            cfg.CreateMap<Source, Destination>();
            cfg.CreateMap<Source, DerivedDestination>();
        }).CreateMapper();
        var source = new Source { Value = 1, Extra = 7 };
        for (int round = 0; round < 2; round++)
        {
            foreach (bool derived in new[] { derivedFirst, !derivedFirst })
            {
                Destination destination = derived ? new DerivedDestination() : new Destination();
                mapper.Map<Source, Destination>(source, destination).ShouldBeSameAs(destination);
                destination.Value.ShouldBe(1);
                if (derived)
                {
                    ((DerivedDestination)destination).Extra.ShouldBe(7);
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_runtime_source_type_of_a_null_source_is_part_of_the_key(bool otherFirst)
    {
        var mapper = new MapperConfiguration(cfg =>
        {
            cfg.CreateMap<Source, Marker>().ConvertUsing(s => new Marker { From = "Source" });
            cfg.CreateMap<OtherSource, Marker>().ConvertUsing(s => new Marker { From = "OtherSource" });
        }).CreateMapper();
        Type[] types = otherFirst ? [typeof(OtherSource), typeof(Source)] : [typeof(Source), typeof(OtherSource)];
        for (int round = 0; round < 2; round++)
        {
            foreach (var type in types)
            {
                ((Marker)mapper.Map(null, type, typeof(Marker))).From.ShouldBe(type.Name);
            }
        }
    }

    static MapperConfiguration FiveSources() => new(cfg =>
    {
        cfg.CreateMap<One, Destination>();
        cfg.CreateMap<Two, Destination>();
        cfg.CreateMap<Three, Destination>();
        cfg.CreateMap<Four, Destination>();
        cfg.CreateMap<Five, Destination>();
    });

    static Numbered[] OfEachType() =>
        [new One { Value = 1 }, new Two { Value = 2 }, new Three { Value = 3 }, new Four { Value = 4 }, new Five { Value = 5 }];

    [Fact]
    public void A_requested_pair_keeps_exactly_4_runtime_types()
    {
        var config = FiveSources();
        var mapper = config.CreateMapper();
        var sources = OfEachType();
        for (int round = 0; round < 2; round++)
        {
            foreach (var source in sources)
            {
                mapper.Map<Destination>(source).Value.ShouldBe(source.Value);
            }
        }
        foreach (var source in sources)
        {
            Poison(config, source.GetType(), typeof(Destination));
        }
        foreach (var source in sources[..4])
        {
            mapper.Map<Destination>(source).Value.ShouldBe(source.Value);
        }
        Should.Throw<InvalidOperationException>(() => mapper.Map<Destination>(sources[4]));
    }

    public class Src<TFirst, TSecond> : Numbered
    {
    }

    static Destination Typed<TSource>(IMapper mapper, object source) => mapper.Map<TSource, Destination>((TSource)source);

    // For each pair of the cache table, the runtime types of its entries.
    static List<(object Source, object Destination)[]> CachedPairs(MapperConfiguration config) =>
        ((IEnumerable)Field(Field(config, "PlanCache"), "_table")).OfType<IEnumerable>()
            .Select(entries => entries.Cast<object>()
                .Select(e => (e.GetType().GetProperty("Source").GetValue(e), e.GetType().GetProperty("Destination").GetValue(e)))
                .ToArray())
            .ToList();

    [Fact]
    public void Concurrent_first_use_keeps_each_configuration_and_each_pair_apart()
    {
        Type[] markers = [typeof(bool), typeof(byte), typeof(sbyte), typeof(char), typeof(short), typeof(ushort), typeof(int),
            typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal), typeof(string), typeof(Guid)];
        var types = markers.SelectMany(first => markers, (first, second) => typeof(Src<,>).MakeGenericType(first, second))
            .Take(200).ToArray();
        var sources = types.Select((type, index) =>
        {
            var source = (Numbered)Activator.CreateInstance(type);
            source.Value = index;
            return source;
        }).ToArray();
        var typed = types.Select(type => typeof(PlanCacheTests).GetMethod(nameof(Typed), BindingFlags.Static | BindingFlags.NonPublic)
            .MakeGenericMethod(type).CreateDelegate<Func<IMapper, object, Destination>>()).ToArray();
        string[] owners = ["first", "second"];
        var configs = owners.Select(owner => new MapperConfiguration(cfg =>
        {
            foreach (var type in types)
            {
                cfg.CreateMap(type, typeof(Destination)).ForMember("Owner", o => o.MapFrom(_ => owner));
            }
        })).ToArray();
        var mappers = configs.Select(c => c.CreateMapper()).ToArray();
        var errors = new ConcurrentQueue<Exception>();
        using var start = new Barrier(16);
        var threads = Enumerable.Range(0, 16).Select(_ => new Thread(() =>
        {
            try
            {
                start.SignalAndWait();
                for (int i = 0; i < types.Length; i++)
                {
                    for (int c = 0; c < mappers.Length; c++)
                    {
                        // one requested pair for each type, then one requested pair that all types share
                        foreach (var result in new[] { typed[i](mappers[c], sources[i]), mappers[c].Map<Destination>(sources[i]) })
                        {
                            result.Value.ShouldBe(i);
                            result.Owner.ShouldBe(owners[c]);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                errors.Enqueue(e);
            }
        })).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }
        foreach (var thread in threads)
        {
            thread.Join();
        }

        errors.ShouldBeEmpty();
        foreach (var config in configs)
        {
            var pairs = CachedPairs(config);
            pairs.Count.ShouldBe(types.Length + 1);
            pairs.Count(entries => entries.Length == 1).ShouldBe(types.Length);
            pairs.Count(entries => entries.Length == 4).ShouldBe(1);
            foreach (var entries in pairs)
            {
                entries.Distinct().Count().ShouldBe(entries.Length);
            }
        }
    }

    // Runs the action on a thread of its own while this thread holds the private lock of the cache.
    static void ShouldFinishWhileLocked(object cache, Action action)
    {
        Task task;
        lock (Field(cache, "_lock"))
        {
            task = Task.Factory.StartNew(action, TaskCreationOptions.LongRunning);
            task.Wait(TimeSpan.FromSeconds(20)).ShouldBeTrue("the call waited for the lock of the plan cache");
        }
    }

    [Fact]
    public void Full_pair_does_not_take_the_lock()
    {
        var config = FiveSources();
        var mapper = config.CreateMapper();
        var sources = OfEachType();
        foreach (var source in sources)
        {
            mapper.Map<Destination>(source);
        }
        // the fifth plan is in the dictionary, and the pair is full
        ShouldFinishWhileLocked(Field(config, "PlanCache"), () => mapper.Map<Destination>(sources[4]).Value.ShouldBe(5));
    }

    // PlanCache is internal. The ids are passed in, so no test uses up the PairId counter.
    static void Add(object cache, int pairId, Delegate plan) =>
        cache.GetType().GetMethod("Add").Invoke(cache, [pairId, typeof(Source), typeof(Destination), plan]);

    static object Find(object cache, int pairId) =>
        cache.GetType().GetMethod("Find").Invoke(cache, [pairId, typeof(Source), typeof(Destination)]);

    static Array Table(object cache) => (Array)Field(cache, "_table");

    [Fact]
    public void Add_ignores_a_key_that_is_present()
    {
        var cache = Field(Plain(), "PlanCache");
        Action plan = () => { };
        Add(cache, 10, plan);
        Add(cache, 10, plan);
        ((Array)Table(cache).GetValue(10)).Length.ShouldBe(1);
        Find(cache, 10).ShouldBeSameAs(plan);
    }

    [Fact]
    public void An_id_at_the_limit_is_not_cached_and_does_not_take_the_lock()
    {
        var cache = Field(Plain(), "PlanCache");
        Action plan = () => { };
        // the table must first be longer than half the limit, so that doubling it would pass the limit
        Add(cache, 5000, plan);
        var length = Table(cache).Length;
        Add(cache, 8192, plan);
        Find(cache, 8192).ShouldBeNull();
        Table(cache).Length.ShouldBe(length);
        ShouldFinishWhileLocked(cache, () => Add(cache, 8192, plan));
        Add(cache, 8191, plan);
        Table(cache).Length.ShouldBeLessThanOrEqualTo(8192);
        Find(cache, 8191).ShouldBeSameAs(plan);
        Find(cache, 5000).ShouldBeSameAs(plan);
    }

    [Fact]
    public void Add_checks_for_a_full_pair_again_under_the_lock()
    {
        var cache = Field(Plain(), "PlanCache");
        var add = cache.GetType().GetMethod("Add").CreateDelegate<Action<int, Type, Type, Delegate>>(cache);
        Action plan = () => { };
        foreach (var type in new[] { typeof(One), typeof(Two), typeof(Three) })
        {
            add(10, type, typeof(Destination), plan);
        }
        var late = new Thread(() => add(10, typeof(Five), typeof(Destination), plan));
        lock (Field(cache, "_lock"))
        {
            late.Start();
            // it saw 3 entries before the lock and now waits for the lock, while this thread adds the 4th
            SpinWait.SpinUntil(() => (late.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(20))
                .ShouldBeTrue("the call did not wait for the lock of the plan cache");
            add(10, typeof(Four), typeof(Destination), plan);
        }
        late.Join();
        ((Array)Table(cache).GetValue(10)).Length.ShouldBe(4);
    }
}
