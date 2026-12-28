using System;
using System.Runtime.CompilerServices;

using ProtoBuf;

namespace MapSync;

[ProtoContract]
public record class ConfigServer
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

    public event Action<string>? PropertyChanged;

    protected void notifyPropertyChanged([CallerMemberName] string propertyName = "")
        => this.PropertyChanged?.Invoke(propertyName);
}
