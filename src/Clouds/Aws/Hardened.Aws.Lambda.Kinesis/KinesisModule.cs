using DependencyModules.Runtime.Attributes;
using DependencyModules.Runtime.Interfaces;
using Hardened.Aws.Lambda.Runtime.Adapters;
using Hardened.Aws.Lambda.Runtime.Modules;
using Hardened.Requests.Abstract.RequestFilter;
using Hardened.Requests.Runtime.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.Aws.Lambda.Kinesis;

/// <summary>
/// Registers the Kinesis adapter, applied to an application as <c>[KinesisModule]</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A module rather than an unconditional registration, and that is what makes it trimmable.</b>
/// Nothing in this assembly references <see cref="KinesisAdapter"/> except this module, and nothing
/// references this module until an application applies it - so a function that handles no queue
/// carries no SQS adapter, no <c>SqsSerializerContext</c>, and no
/// <c>Amazon.Lambda.SQSEvents.dll</c>, because the linker finds nothing rooting them. That only
/// holds while each adapter keeps its own serializer context: one shared context would root every
/// event type in the package and leave the modules deciding nothing.
/// </para>
/// <para>
/// An application does not normally write this. <c>[Stream]</c> on a handler is what selects it,
/// through the <c>HardenedStreamModule</c> build property this package declares - which is also how
/// the same handler reaches an Event Hubs adapter on Azure.
/// </para>
/// </remarks>
[DependencyModule]
[LambdaRuntimeModule]
[ImportServices(typeof(BatchFilterServiceCollectionExtensions))]
public partial class KinesisModule : IServiceCollectionConfiguration
{
    /// <summary>
    /// Whether the event source mapping was deployed with <c>ReportBatchItemFailures</c>, letting a
    /// failed message be returned on its own instead of failing the whole invocation.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nullable, and every module property here has to be: DependencyModules generates the module
    /// attribute with each property defaulting to <c>default(T)</c> and copies it across guarded by
    /// a null check <em>only for a nullable one</em>. A non-nullable <c>bool</c> would be assigned
    /// false by <c>[KinesisModule]</c> written with no arguments, which is the same value but would
    /// silently overwrite anything set another way later.
    /// </para>
    /// <para>
    /// It has to match the deployment. Reporting failures to a mapping that did not ask for them
    /// means the report is discarded and every failed message is marked handled, so this is off
    /// until something says otherwise.
    /// </para>
    /// </remarks>
    public bool? ReportBatchItemFailures { get; set; }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IPayloadAdapter>(
            new KinesisAdapter(ReportBatchItemFailures ?? false)
        );
    }

    /// <summary>
    /// By type alone, so applying the module twice loads one Kinesis adapter.
    /// </summary>
    /// <remarks>
    /// Declared rather than left to the generated default, which compares the same way but warns
    /// (DM0018) because a settable property then makes the first instance reached win. That is the
    /// intended behaviour and the warning is fair, so it is said here instead: two Kinesis adapters in
    /// one function would both claim every queue payload and the second would never run, so keying
    /// equality on <see cref="ReportBatchItemFailures"/> to load both would be worse than picking
    /// one. Two declarations disagreeing about the flag is a contradiction about a single
    /// deployment - the mapping either reports item failures or it does not.
    /// </remarks>
    public override bool Equals(object? obj) => obj is KinesisModule;

    public override int GetHashCode() => typeof(KinesisModule).GetHashCode();
}
