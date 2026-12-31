using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
namespace BarotraumaLegacyRestoration.Engineering;

internal static class EngineeringBus
{
    private const string Prefix="BC1|";
    internal static string Encode(IReadOnlyDictionary<string,string> values)
    {
        if(values.Count>8)throw new PanelProgram.Fault("bus channel limit");
        var b=new StringBuilder(Prefix);
        foreach(var (key,value) in values.OrderBy(p=>p.Key,StringComparer.Ordinal)){
            if(!ClassicEngineeringUnit.Channel(key)||value.Length>96)throw new PanelProgram.Fault("bus field");
            b.Append(key).Append(':').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
        return b.ToString();
    }
    internal static bool Decode(string data,out Dictionary<string,string> values)
    {
        values=new();if(data.Length>1024||!data.StartsWith(Prefix,StringComparison.Ordinal))return false;
        int pos=Prefix.Length;
        while(pos<data.Length){
            int colon=data.IndexOf(':',pos);if(colon<pos||colon-pos>24)return false;
            string key=data.Substring(pos,colon-pos);int end=data.IndexOf(':',colon+1);
            if(end<0||end-colon>3||!ClassicEngineeringUnit.Channel(key)||
               !int.TryParse(data.AsSpan(colon+1,end-colon-1),NumberStyles.None,CultureInfo.InvariantCulture,out int len)||
               len>96||end+1+len>data.Length||values.Count>=8||!values.TryAdd(key,data.Substring(end+1,len)))return false;
            pos=end+1+len;
        }
        return true;
    }
}
