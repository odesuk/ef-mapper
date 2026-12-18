using EFMapper.Internal;
using System.Reflection;

namespace EFMapper.UnitTests;

public class CustomConfigurationTests
{
    [Fact]
    public void Should_use_the_original_generic_plan_for_custom_configurations()
    {
        var configuration = DispatchProxy.Create<IGlobalConfiguration, ConfigurationProxy>();
        var mapper = new Mapper(configuration, Activator.CreateInstance);
        mapper.Map<int, string>(42).ShouldBe("42");
    }

    public class ConfigurationProxy : DispatchProxy
    {
        protected override object Invoke(MethodInfo method, object[] args)
        {
            method.Name.ShouldBe(nameof(IGlobalConfiguration.GetExecutionPlan));
            method.IsGenericMethod.ShouldBeTrue();
            return (Func<int, string, ResolutionContext, string>)((source, _, _) => source.ToString());
        }
    }
}
