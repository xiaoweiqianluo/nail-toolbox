namespace Nail.Tools
{
    public interface ITool
    {
        string Id { get; }
        string DisplayName { get; }
        string? MenuIconResource { get; }
        bool IsActive { get; }
        void Activate();
        void Deactivate();
    }
}
