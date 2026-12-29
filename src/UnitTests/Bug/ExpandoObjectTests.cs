using System.ComponentModel;
using System.Dynamic;

namespace EFMapper.UnitTests.Bug;

// An ExpandoObject is read and written as a dictionary. The results are the same as with the dynamic binder.
public class ExpandoObjectTests
{
    public class Bag
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Note { get; set; }
    }

    public class Outer
    {
        public Bag Inner { get; set; }
    }

    static readonly IMapper Mapper = new MapperConfiguration(_ => { }).CreateMapper();

    static ExpandoObject Expando(params (string Name, object Value)[] members)
    {
        var expando = new ExpandoObject();
        foreach (var (name, value) in members)
        {
            ((IDictionary<string, object>)expando)[name] = value;
        }
        return expando;
    }

    static string Members(ExpandoObject expando) => string.Join(",", expando.Select(m => m.Key + "=" + m.Value));

    [Fact]
    public void An_absent_member_keeps_the_destination_value_without_an_exception()
    {
        var source = Expando(("Id", 2));
        // compiles the plan before the count starts
        Mapper.Map((object)source, new Bag());
        var destination = new Bag { Id = 1, Name = "keep" };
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
            Mapper.Map((object)source, destination);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }
        (destination.Id, destination.Name).ShouldBe((2, "keep"));
        count.ShouldBe(0);
    }

    [Fact]
    public void A_present_null_is_mapped()
    {
        var destination = new Bag { Id = 9, Name = "old", Note = "old" };
        Mapper.Map((object)Expando(("Id", null), ("Name", null)), destination);
        (destination.Id, destination.Name, destination.Note).ShouldBe((0, null, "old"));
    }

    [Fact]
    public void Member_names_are_case_sensitive()
    {
        var destination = new Bag { Id = 9, Name = "keep" };
        Mapper.Map((object)Expando(("ID", 1), ("name", "x"), ("Note", "n")), destination);
        (destination.Id, destination.Name, destination.Note).ShouldBe((9, "keep", "n"));
    }

    [Fact]
    public void A_nested_ExpandoObject_is_mapped_into_the_existing_member()
    {
        var inner = new Bag { Id = 1, Name = "keep" };
        var destination = new Outer { Inner = inner };
        Mapper.Map((object)Expando(("Inner", Expando(("Id", 2)))), destination);
        destination.Inner.ShouldBeSameAs(inner);
        (inner.Id, inner.Name).ShouldBe((2, "keep"));
    }

    [Fact]
    public void Each_ExpandoObject_in_a_list_has_its_own_members()
    {
        var list = Mapper.Map<List<Bag>>(new List<ExpandoObject> { Expando(("Id", 1)), Expando(("Name", "b")), null });
        list.Count.ShouldBe(3);
        (list[0].Id, list[0].Name).ShouldBe((1, null));
        (list[1].Id, list[1].Name).ShouldBe((0, "b"));
        list[2].ShouldBeNull();
    }

    [Fact]
    public void A_new_ExpandoObject_gets_the_members_in_source_order()
    {
        var destination = Mapper.Map<ExpandoObject>(new Bag { Id = 1, Name = "n" });
        Members(destination).ShouldBe("Id=1,Name=n,Note=");
    }

    [Fact]
    public void An_existing_ExpandoObject_keeps_its_order_and_other_members_and_raises_events()
    {
        var destination = Expando(("Other", 5), ("Name", "old"));
        var events = new List<string>();
        ((INotifyPropertyChanged)destination).PropertyChanged += (_, e) => events.Add(e.PropertyName);
        var source = new Bag { Id = 1, Name = "n" };

        Mapper.Map(source, destination).ShouldBeSameAs(destination);
        Members(destination).ShouldBe("Other=5,Name=n,Id=1,Note=");
        events.ShouldBe(new[] { "Id", "Name", "Note" });

        events.Clear();
        // the second map boxes Id again; Name and Note keep the same reference
        Mapper.Map(source, destination);
        events.ShouldBe(new[] { "Id" });
    }

    [Fact]
    public void An_exception_from_a_PropertyChanged_handler_reaches_the_caller()
    {
        var destination = Expando(("Id", 5));
        var error = new InvalidOperationException("handler");
        ((INotifyPropertyChanged)destination).PropertyChanged += (_, _) => throw error;

        var thrown = Should.Throw<Exception>(() => Mapper.Map(new Bag { Id = 1 }, destination));

        var chain = new List<string>();
        for (var e = thrown; e != null; e = e.InnerException)
        {
            chain.Add(e.GetType().Name);
        }
        string.Join(">", chain).ShouldBe("EFMapperMappingException>InvalidOperationException");
        thrown.InnerException.ShouldBeSameAs(error);
    }

    [Fact]
    public void A_DynamicObject_source_with_an_absent_member_keeps_the_destination_value()
    {
        dynamic source = new EFMapper.UnitTests.Mappers.Dynamic.DynamicDictionary();
        source.Id = 2;
        var destination = new Bag { Name = "keep" };
        Mapper.Map((object)source, destination);
        (destination.Id, destination.Name).ShouldBe((2, "keep"));
    }
}
