using System.Dynamic;
using System.Runtime.CompilerServices;
using Microsoft.CSharp.RuntimeBinder;
using Binder = Microsoft.CSharp.RuntimeBinder.Binder;
namespace EFMapper.Internal.Mappers;
public sealed class FromDynamicMapper : IObjectMapper
{
    internal static readonly MethodInfo MapMethodInfo = typeof(FromDynamicMapper).GetStaticMethod(nameof(Map));
    private static object Map(object source, object destination, Type destinationType, ResolutionContext context, ProfileMap profileMap)
    {
        destination ??= ObjectFactory.CreateInstance(destinationType);
        var destinationTypeDetails = profileMap.CreateTypeDetails(destinationType);
        var expando = source as ExpandoObject;
        foreach (var member in destinationTypeDetails.WriteAccessors)
        {
            object sourceMemberValue;
            if (expando != null)
            {
                if (!((IDictionary<string, object>)expando).TryGetValue(member.Name, out sourceMemberValue))
                {
                    continue;
                }
            }
            else
            {
                try
                {
                    sourceMemberValue = GetDynamically(member.Name, source);
                }
                catch (RuntimeBinderException)
                {
                    continue;
                }
            }
            var destinationMemberValue = context.MapMember(member, sourceMemberValue, destination);
            member.SetMemberValue(destination, destinationMemberValue);
        }
        return destination;
    }
    private static object GetDynamically(string memberName, object target)
    {
        var binder = Binder.GetMember(CSharpBinderFlags.None, memberName, null, [CSharpArgumentInfo.Create(CSharpArgumentInfoFlags.None, null)]);
        var callsite = CallSite<Func<CallSite, object, object>>.Create(binder);
        return callsite.Target(callsite, target);
    }
    public bool IsMatch(TypePair context) => context.SourceType.IsDynamic() && !context.DestinationType.IsDynamic();
    public Expression MapExpression(IGlobalConfiguration configuration, ProfileMap profileMap,
        MemberMap memberMap, Expression sourceExpression, Expression destExpression) =>
        Call(MapMethodInfo, sourceExpression, destExpression.ToObject(), Constant(destExpression.Type), ContextParameter, Constant(profileMap));
}