namespace MavLinkSharp
{
    /// <summary>
    /// Represents a compile-time generated MAVLink dialect that can register its metadata into a <see cref="MavLinkContext"/>.
    /// </summary>
    public interface IMavLinkGeneratedDialect
    {
        /// <summary>
        /// The dialect name.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Registers this dialect's messages, enums, and commands into the target context metadata.
        /// </summary>
        /// <param name="context">The context to populate.</param>
        void Register(MavLinkContext context);
    }
}
