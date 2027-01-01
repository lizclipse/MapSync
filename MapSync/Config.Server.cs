using System.Runtime.CompilerServices;

using ProtoBuf;

namespace MapSync;

[ProtoContract]
public record class ServerConfig
{
    [ProtoMember(1)]
    public bool WaypointSyncingEnabled
    {
        get; set
        {
            if (field == value) return;
            field = value;
            this.notifyPropertyChanged();
        }
    }

    public class PropertyChangedArgs : EventArgs
    {
        public required string PropertyName { get; init; }
    }
    public event EventHandler<ServerConfig, PropertyChangedArgs>? PropertyChanged;

    protected void notifyPropertyChanged([CallerMemberName] string propertyName = "")
        => this.PropertyChanged?.Invoke(this, new() { PropertyName = propertyName });
}
