using System.Linq.Expressions;

namespace EFMapper.UnitTests.Bug;

// A MapFrom expression that meets a null related object gives the default value without an exception.
// The values are the same as with the exception.
public class NullRelationTests
{
    public class Customer
    {
        public string First { get; set; }
        public string Last { get; set; }
        public int Age { get; set; }
        public Customer Parent { get; set; }
        public string With(string suffix) => First + suffix;
    }

    public class Box
    {
        public Box(string value) => Value = value;
        public string Value { get; }
    }

    public struct Point
    {
        public Customer Owner { get; set; }
    }

    public class Order
    {
        int _reads;
        readonly Customer _tracked = new() { First = "t" };
        public string Name { get; set; }
        public Customer Customer { get; set; }
        public int? Amount { get; set; }
        public Point Point { get; set; }
        public Customer Tracked
        {
            get
            {
                _reads++;
                return _tracked;
            }
        }
        public int Reads() => _reads;
        public string Boom => throw new NullReferenceException("getter");
    }

    public class Result<T>
    {
        public T V { get; set; }
    }

    static (T Value, int Exceptions) Map<TSource, TDestination, T>(IMapper mapper, TSource source, Func<TDestination, T> read)
    {
        // compiles the plan before the count starts
        mapper.Map<TSource, TDestination>(source);
        int thread = Environment.CurrentManagedThreadId, count = 0;
        void Count(object sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (Environment.CurrentManagedThreadId == thread)
            {
                count++;
            }
        }
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            return (read(mapper.Map<TSource, TDestination>(source)), count);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }
    }

    static IMapper Create<T>(Expression<Func<Order, T>> from) =>
        new MapperConfiguration(c => c.CreateMap<Order, Result<T>>().ForMember(d => d.V, o => o.MapFrom(from))).CreateMapper();

    static (T Value, int Exceptions) MapFrom<T>(Expression<Func<Order, T>> from, Order source = null) =>
        Map(Create(from), source ?? new Order(), (Result<T> r) => r.V);

    static void NoException<T>(Expression<Func<Order, T>> from, T expected, Order source = null)
    {
        var (value, exceptions) = MapFrom(from, source);
        value.ShouldBe(expected);
        exceptions.ShouldBe(0);
    }

    [Fact]
    public void Member_chain() => NoException(s => s.Customer.Parent.First.Length + 1, 0);

    [Fact]
    public void Member_chain_with_a_null_second_receiver() =>
        NoException(s => s.Customer.Parent.First + "x", null, new Order { Customer = new() });

    [Fact]
    public void Concatenation() => NoException(s => s.Customer.First + " " + s.Customer.Last, null);

    [Fact]
    public void Concatenation_with_the_null_relation_last() => NoException(s => s.Name + " " + s.Customer.Last, null);

    [Fact]
    public void Conditional() => NoException(s => s.Customer.Age > 1 ? "a" : string.Empty, null);

    [Fact]
    public void Coalesce() => NoException(s => s.Customer.First ?? "x", null);

    [Fact]
    public void Call_without_arguments() => NoException(s => s.Customer.ToString() + "!", null);

    [Fact]
    public void Receiver_behind_a_value_type() => NoException(s => s.Point.Owner.First + "x", null);

    [Fact]
    public void Argument_of_a_constructor() => NoException(s => new Box(s.Customer.First).Value, null);

    public struct Money
    {
        public string Text;
        public static string operator +(in Money money, string suffix) => money.Text + suffix;
    }

    static string Read(in string value) => value;

    // shapes where the compiler cannot jump out, each after another operand so that the stack is not empty
    [Fact]
    public void Shapes_that_cannot_hold_a_jump_map_as_before()
    {
        var order = new Order { Name = "n", Amount = 2, Point = new() { Owner = new() { First = "o" } }, Customer = new() { First = "c", Age = 3 } };
        var empty = new Order { Name = "n" };
        void Check(Expression<Func<Order, string>> from, string filled, string nulls)
        {
            MapFrom(from, order).Value.ShouldBe(filled);
            MapFrom(from, empty).Value.ShouldBe(nulls);
        }
        Check(s => s.Name + s.Amount.HasValue, "nTrue", "nFalse");
        Check(s => s.Name + s.Point.Owner.First, "no", null);
        Check(s => s.Name + s.Amount.GetValueOrDefault(s.Customer.Age), "n2", null);
        Check(s => s.Name + s.Amount.ToString(), "n2", "n");
        Check(s => s.Name + new Money { Text = s.Customer.First }.Text, "nc", null);
        Check(s => s.Name + (new Money { Text = s.Customer.First } + "!"), "nc!", null);
        Check(s => s.Name + Read(s.Customer.First), "nc", null);
    }

    [Fact]
    public void A_relation_that_is_not_null_is_mapped() => NoException(
        s => s.Customer.First + " " + s.Customer.ToString().Length + new Box(s.Customer.Last).Value,
        "a " + typeof(Customer).ToString().Length + "b",
        new Order { Customer = new() { First = "a", Last = "b" } });

    public class CtorDto
    {
        public CtorDto(string v) => V = v;
        public string V { get; }
    }

    [Fact]
    public void Constructor_parameter()
    {
        var mapper = new MapperConfiguration(c => c.CreateMap<Order, CtorDto>()
            .ForCtorParam("v", o => o.MapFrom(s => s.Customer.First + "x"))).CreateMapper();
        Map(mapper, new Order(), (CtorDto d) => d.V).ShouldBe((null, 0));
    }

    [Fact]
    public void Included_member_that_is_null()
    {
        var mapper = new MapperConfiguration(c =>
        {
            c.CreateMap<Order, Result<string>>().IncludeMembers(s => s.Customer);
            c.CreateMap<Customer, Result<string>>(MemberList.None).ForMember(d => d.V, o => o.MapFrom(s => s.First + s.Last));
        }).CreateMapper();
        mapper.Map<Result<string>>(new Order { Customer = new() { First = "a", Last = "b" } }).V.ShouldBe("ab");
        Map(mapper, new Order(), (Result<string> d) => d.V).ShouldBe((null, 0));
    }

    [Fact]
    public void A_handmade_try_block_keeps_its_own_catch()
    {
        var order = Expression.Parameter(typeof(Order));
        var first = Expression.Property(Expression.Property(order, nameof(Order.Customer)), nameof(Customer.First));
        var from = Expression.Lambda<Func<Order, string>>(
            Expression.TryCatch(first, Expression.Catch(typeof(NullReferenceException), Expression.Constant("caught"))), order);
        MapFrom(from).Value.ShouldBe("caught");
    }

    public class Counter
    {
        public string Text = "a";
        public int Count { get; set; }
    }

    public delegate string Append(ref string text);

    public class Holder
    {
        public Counter Counter { get; set; }
        public Append Append = (ref string text) => text += "r";
    }

    [Fact]
    public void A_ref_argument_of_a_delegate_is_written_back()
    {
        var mapper = new MapperConfiguration(c => c.CreateMap<Holder, Result<string>>()
            .ForMember(d => d.V, o => o.MapFrom(s => s.Append(ref s.Counter.Text) + s.Counter.Text))).CreateMapper();
        mapper.Map<Result<string>>(new Holder { Counter = new() }).V.ShouldBe("arar");
        mapper.Map<Result<string>>(new Holder()).V.ShouldBeNull();
    }

    public class Truth
    {
        public bool Value;
        public static bool operator true(Truth truth) => truth.Value;
        public static bool operator false(Truth truth) => !truth.Value;
        public static Truth operator &(Truth left, Truth right) => new() { Value = left.Value & right.Value };
        public static Truth operator |(Truth left, Truth right) => new() { Value = left.Value | right.Value };
    }

    public class Truths
    {
        public Truth Left { get; set; }
        public Truths Other { get; set; }
    }

    [Fact]
    public void A_user_defined_logical_operator_maps_as_before()
    {
        var mapper = new MapperConfiguration(c => c.CreateMap<Truths, Result<string>>().ForMember(d => d.V,
            o => o.MapFrom(s => (s.Left && s.Other.Left).Value + "," + (s.Left || s.Other.Left).Value))).CreateMapper();
        var other = new Truths { Left = new() };
        mapper.Map<Result<string>>(new Truths { Left = new() { Value = true }, Other = other }).V.ShouldBe("False,True");
        mapper.Map<Result<string>>(new Truths { Left = new(), Other = other }).V.ShouldBe("False,False");
        mapper.Map<Result<string>>(new Truths { Left = new() { Value = true } }).V.ShouldBeNull();
    }

    public class Price
    {
        public decimal? Amount { get; set; }
        public int Count { get; set; }
        public Price Other { get; set; }
    }

    [Fact]
    public void A_null_operand_of_a_lifted_operator_still_skips_the_right_operand()
    {
        var mapper = new MapperConfiguration(c => c.CreateMap<Price, Result<string>>()
            .ForMember(d => d.V, o => o.MapFrom(s => "[" + (s.Amount + s.Other.Amount) + "]"))).CreateMapper();
        mapper.Map<Result<string>>(new Price()).V.ShouldBe("[]");
        mapper.Map<Result<string>>(new Price { Amount = 1 }).V.ShouldBeNull();
        mapper.Map<Result<string>>(new Price { Amount = 1, Other = new() { Amount = 2 } }).V.ShouldBe("[3]");
    }

    [Fact]
    public void A_checked_negation_maps_as_before()
    {
        var mapper = new MapperConfiguration(c => c.CreateMap<Price, Result<int>>()
            .ForMember(d => d.V, o => o.MapFrom(s => checked(-s.Other.Count)))).CreateMapper();
        mapper.Map<Result<int>>(new Price { Other = new() { Count = 2 } }).V.ShouldBe(-2);
        mapper.Map<Result<int>>(new Price()).V.ShouldBe(0);
    }

    public class ReadOnlyBox
    {
        public readonly Point Point;
    }

    [Fact]
    public void A_nested_binding_on_a_readonly_struct_field_maps_as_before()
    {
        var order = Expression.Parameter(typeof(Order));
        var box = Expression.MemberInit(Expression.New(typeof(ReadOnlyBox)), Expression.MemberBind(typeof(ReadOnlyBox).GetField(nameof(ReadOnlyBox.Point)),
            Expression.Bind(typeof(Point).GetProperty(nameof(Point.Owner)), Expression.Property(Expression.Property(order, nameof(Order.Customer)), nameof(Customer.Parent)))));
        var mapper = Create(Expression.Lambda<Func<Order, ReadOnlyBox>>(box, order));
        mapper.Map<Result<ReadOnlyBox>>(new Order { Customer = new() { Parent = new() } }).V.Point.Owner.ShouldBeNull();
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(5000, 1)]
    public void A_very_deep_expression_maps_as_before(int levels, int expectedExceptions)
    {
        var order = Expression.Parameter(typeof(Order));
        Expression sum = Expression.Property(Expression.Property(order, nameof(Order.Customer)), nameof(Customer.Age));
        for (int i = 0; i < levels; i++)
        {
            sum = Expression.Add(sum, Expression.Constant(1));
        }
        var from = Expression.Lambda<Func<Order, int>>(sum, order);
        (int, int) filled = default, empty = default;
        var thread = new Thread(() =>
        {
            filled = MapFrom(from, new Order { Customer = new() { Age = 5 } });
            empty = MapFrom(from);
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        filled.ShouldBe((levels + 5, 0));
        empty.ShouldBe((0, expectedExceptions));
    }

    [Theory]
    [InlineData(ExpressionType.Assign, 5)]
    [InlineData(ExpressionType.AddAssign, 7)]
    [InlineData(ExpressionType.PreIncrementAssign, 3)]
    [InlineData(ExpressionType.PostIncrementAssign, 2)]
    public void A_handmade_assignment_keeps_its_target(ExpressionType type, int expected)
    {
        var holder = Expression.Parameter(typeof(Holder));
        var count = Expression.Property(Expression.Property(holder, nameof(Holder.Counter)), nameof(Counter.Count));
        Expression body = type is ExpressionType.Assign or ExpressionType.AddAssign ?
            Expression.MakeBinary(type, count, Expression.Constant(5)) : Expression.MakeUnary(type, count, null);
        var from = Expression.Lambda<Func<Holder, int>>(body, holder);
        var mapper = new MapperConfiguration(c => c.CreateMap<Holder, Result<int>>().ForMember(d => d.V, o => o.MapFrom(from))).CreateMapper();
        mapper.Map<Result<int>>(new Holder { Counter = new() { Count = 2 } }).V.ShouldBe(expected);
        mapper.Map<Result<int>>(new Holder()).V.ShouldBe(0);
    }

    [Fact]
    public void A_getter_of_a_member_access_runs_once()
    {
        var order = new Order();
        var mapper = Create(s => s.Tracked.First + "x");
        Map(mapper, order, (Result<string> r) => r.V).ShouldBe(("tx", 0));
        // one read for the warm-up and one for the counted call
        order.Reads().ShouldBe(2);
    }

    [Fact]
    public void A_getter_of_a_call_without_arguments_runs_once()
    {
        var order = new Order();
        var mapper = Create(s => s.Tracked.ToString() + "x");
        mapper.Map<Result<string>>(order);
        order.Reads().ShouldBe(1);
    }

    [Fact]
    public void A_getter_before_a_null_receiver_still_runs()
    {
        var order = new Order();
        var mapper = Create(s => s.Tracked.First + s.Customer.First);
        Map(mapper, order, (Result<string> r) => r.V).ShouldBe((null, 0));
        order.Reads().ShouldBe(2);
    }

    [Fact]
    public void A_NullReferenceException_from_user_code_gives_the_default()
    {
        var (value, exceptions) = MapFrom(s => s.Boom + "x");
        value.ShouldBeNull();
        exceptions.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void A_call_with_arguments_on_a_null_receiver_gives_the_default()
    {
        var (value, exceptions) = MapFrom(s => s.Customer.With("x") + "");
        value.ShouldBeNull();
        exceptions.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void A_null_relation_allocates_only_the_destination()
    {
        var mapper = Create(s => s.Customer.First + " " + s.Customer.Last);
        var order = new Order();
        mapper.Map<Order, Result<string>>(order);
        long minimum = long.MaxValue;
        for (int i = 0; i < 100; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            mapper.Map<Order, Result<string>>(order);
            minimum = Math.Min(minimum, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        minimum.ShouldBeLessThanOrEqualTo(104);
    }
}
