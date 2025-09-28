using System;
using System.Threading;
using System.Threading.Tasks;

namespace SimPEAly
{
    /// <summary>
    /// Minimal placeholder definitions for MTP-related abstractions that were referenced in older versions
    /// of the project. These allow the solution to compile until real implementations are provided or
    /// the legacy references are fully removed.
    /// </summary>

    // Represents a generic command that can be issued to a module/controller.
    public enum MtpCommand
    {
        Start,
        Stop,
        Pause,
        Resume,
        Reset
    }

    // Describes a module's static metadata.
    public sealed record MtpModuleDescriptor(string Id, string Name, string Version = "1.0.0");

    // Lifecycle / runtime state of a module.
    public enum MtpModuleState
    {
        Unknown = 0,
        Idle = 1,
        Running = 2,
        Faulted = 3,
        Completed = 4
    }

    // Basic controller interface for driving a module.
    public interface IMtpModuleController
    {
        MtpModuleDescriptor Descriptor { get; }
        MtpModuleState State { get; }

        /// <summary>
        /// Executes a command asynchronously. Returns true if accepted / executed.
        /// </summary>
        Task<bool> ExecuteAsync(MtpCommand command, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// A no-op implementation that can be used as a drop-in until a real controller is wired.
    /// </summary>
    public sealed class NullMtpModuleController : IMtpModuleController
    {
        public MtpModuleDescriptor Descriptor { get; } = new("null", "NullModule");
        public MtpModuleState State { get; private set; } = MtpModuleState.Idle;

        public Task<bool> ExecuteAsync(MtpCommand command, CancellationToken cancellationToken = default)
        {
            State = command switch
            {
                MtpCommand.Start => MtpModuleState.Running,
                MtpCommand.Stop => MtpModuleState.Idle,
                MtpCommand.Reset => MtpModuleState.Idle,
                _ => State
            };
            return Task.FromResult(true);
        }
    }
}
