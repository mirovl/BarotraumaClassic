using System;
using System.Globalization;

namespace BarotraumaLegacyRestoration.Atmospherics;

// Amounts are standard-volume equivalents in Hull.Volume units. Heat capacity per unit is constant.
internal sealed class GasMixture
{
    internal double Oxygen, Carbon, Smoke, Inert;
    internal double Celsius = 20;
    internal double Volume = 1;
    internal double Total => Oxygen + Carbon + Smoke + Inert;
    internal double Pressure => 101.325 * Total / Math.Max(1, Volume) * ((Celsius + 273.15) / 293.15);
    internal double Percent(double n) => Total > 0 ? 100 * n / Total : 0;

    internal static GasMixture Cabin(double volume, double nativePercent)
    {
        double oxygen = volume * .21 * Math.Clamp(nativePercent / 100, 0, 1);
        return new GasMixture { Volume=volume, Oxygen=oxygen, Inert=volume-oxygen };
    }

    internal double MoveTo(GasMixture dest, double request)
    {
        double available=Total;
        if (!(available > 0 && request > 0) || ReferenceEquals(this,dest)) return 0;
        double amount=Math.Min(request,available);
        double fraction=amount/available, previous=dest.Total;
        double o=Oxygen*fraction, c=Carbon*fraction, s=Smoke*fraction, n=Inert*fraction;
        dest.Celsius += (Celsius-dest.Celsius) * (amount/(previous+amount));
        dest.Oxygen+=o; dest.Carbon+=c; dest.Smoke+=s; dest.Inert+=n;
        Oxygen-=o; Carbon-=c; Smoke-=s; Inert-=n;
        return amount;
    }

    // Capacity limits convection and molecular mixing combined. A reversed pressure gradient reverses flow.
    internal static void Exchange(GasMixture a, GasMixture b, double capacity)
    {
        if (capacity<=0 || ReferenceEquals(a,b)) return;
        double gradient=a.Pressure-b.Pressure;
        double advect=Math.Min(capacity*.75,Math.Abs(gradient)/101.325 /
            (1/Math.Max(a.Volume,1)+1/Math.Max(b.Volume,1))*.35);
        if(gradient>0) a.MoveTo(b,advect); else b.MoveTo(a,advect);
        double amount=Math.Min(capacity-advect,Math.Min(a.Total,b.Total)*.12);
        if(amount<=0) return;
        // Simultaneous equal-mass diffusion; a second MoveTo would resample transferred gas.
        double fa=amount/a.Total, fb=amount/b.Total;
        double o=b.Oxygen*fb-a.Oxygen*fa,c=b.Carbon*fb-a.Carbon*fa;
        double s=b.Smoke*fb-a.Smoke*fa,n=b.Inert*fb-a.Inert*fa;
        a.Oxygen+=o;b.Oxygen-=o;a.Carbon+=c;b.Carbon-=c;
        a.Smoke+=s;b.Smoke-=s;a.Inert+=n;b.Inert-=n;
        double delta=b.Celsius-a.Celsius;
        a.Celsius+=delta*fa;b.Celsius-=delta*fb;
    }

    internal string Encode() => FormattableString.Invariant($"{Oxygen:R},{Carbon:R},{Smoke:R},{Inert:R},{Celsius:R}");

    internal bool Restore(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length>180) return false;
        string[] fields=text.Split(',');
        if(fields.Length!=5) return false;
        Span<double> numbers=stackalloc double[5];
        for(int i=0;i<5;i++)
            if(!double.TryParse(fields[i],NumberStyles.Float,CultureInfo.InvariantCulture,out numbers[i]) ||
                !double.IsFinite(numbers[i]) || (i<4 && (numbers[i]<0 || numbers[i]>1e12))) return false;
        if(numbers[4]<-100 || numbers[4]>600) return false;
        Oxygen=numbers[0];Carbon=numbers[1];Smoke=numbers[2];Inert=numbers[3];Celsius=numbers[4];
        return true;
    }
}
