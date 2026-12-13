namespace LenovoBiosManager.Core;

public sealed record WinPePackage(string Component,string Language,Version Version,string State);
public sealed record WinPeInternational(Version ImageVersion,string[] Languages);
public sealed record WinPeCab(string Component,string Language,string RelativePath);

public static class WinPeAdkPolicy
{
    private static readonly string[] Components=["WMI","NetFX","Scripting","PowerShell","StorageWMI"];
    private const int RequiredCount=2;
    private static string[] Values(string output,string label)=>output.Split('\n')
        .Select(l=>l.Trim()).Where(l=>l.Contains(':')&&
            l[..l.IndexOf(':')].Trim().Equals(label,StringComparison.OrdinalIgnoreCase))
        .Select(l=>l[(l.IndexOf(':')+1)..].Trim()).ToArray();

    private static bool Language(string s)=>s.Length is >=5 and <=16&&
        s.Split('-') is {Length:>=2 and <=3}&&
        s.Split('-').All(p=>p.Length is >=2 and <=8&&p.All(char.IsAsciiLetterOrDigit))&&
        s.Split('-')[0].All(char.IsAsciiLetter);

    public static WinPeInternational International(string output)
    {
        var image=Values(output,"Image Version");
        var defaults=Values(output,"Default system UI language");
        var installed=Values(output,"Installed language(s)");
        if(image.Length!=1||!Version.TryParse(image[0],out var version)||version.Major!=10||version.Build<10240||
            defaults.Length!=1||!Language(defaults[0])||installed.Length==0||installed.Length>32)
            throw new InvalidDataException("WinPE image build or language inventory not recognized.");
        var langs=installed.SelectMany(s=>s.Split(',',StringSplitOptions.TrimEntries)).ToArray();
        if(langs.Length>32||langs.Any(l=>!Language(l))||
            langs.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=langs.Length||
            !langs.Contains(defaults[0],StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Missing or ambiguous installed WinPE languages.");
        return new(version,langs.Select(l=>l.ToLowerInvariant()).OrderBy(l=>l,StringComparer.Ordinal).ToArray());
    }

    private static WinPePackage? ParseIdentity(string identity,string state)
    {
        var p=identity.Split('~');
        string? component=Components.SingleOrDefault(c=>p[0].Equals(
            "Microsoft-Windows-WinPE-"+c+"-Package",StringComparison.OrdinalIgnoreCase));
        if(component is null)return null;
        if(p.Length!=5||!p[1].Equals("31bf3856ad364e35",StringComparison.OrdinalIgnoreCase)||
            !p[2].Equals("amd64",StringComparison.OrdinalIgnoreCase)||
            (p[3].Length!=0&&!Language(p[3]))||!Version.TryParse(p[4],out var version)||version.Revision<0)
            throw new InvalidDataException("Unexpected WinPE component identity.");
        return new(component,p[3].ToLowerInvariant(),version,state);
    }

    public static WinPePackage[] Packages(string output)
    {
        var result=new List<WinPePackage>();
        foreach(string line in output.Split('\n'))
        {
            var p=line.Split('|').Select(v=>v.Trim()).ToArray();
            if(p.Length<2)continue;
            var package=ParseIdentity(p[0],p[1]);
            if(package is not null)result.Add(package);
        }
        if(result.GroupBy(p=>(p.Component,p.Language)).Any(g=>g.Count()!=1))
            throw new InvalidDataException("Ambiguous component or language package versions.");
        if(result.Any(p=>p.State!="Installed"))
            throw new InvalidDataException("Existing component has a pending, staged or unsupported state.");
        return result.ToArray();
    }

    public static bool SameBuild(Version a,Version b)=>a.Major==b.Major&&a.Minor==b.Minor&&a.Build==b.Build;

    public static WinPeCab[] Missing(WinPeInternational image,WinPePackage[] installed,bool includeStorageWmi=false)
    {
        if(installed.Any(p=>!SameBuild(p.Version,image.ImageVersion)))
            throw new InvalidDataException("Installed component does not match the WinPE build.");
        var result=new List<WinPeCab>();
        foreach(string component in includeStorageWmi?Components:Components.Take(RequiredCount))
        {
            var neutral=installed.SingleOrDefault(p=>p.Component==component&&p.Language=="");
            var satellites=installed.Where(p=>p.Component==component&&p.Language!="").ToArray();
            if(satellites.Length>0&&(neutral is null||satellites.Any(p=>p.Version!=neutral.Version)))
                throw new InvalidDataException("Language resource version differs from the neutral component.");
            if(neutral is null)result.Add(new(component,"","WinPE-"+component+".cab"));
            foreach(string lang in image.Languages)
                if(!satellites.Any(p=>p.Language==lang))
                    result.Add(new(component,lang,lang+"/WinPE-"+component+"_"+lang+".cab"));
        }
        return result.ToArray();
    }

    // Use the full Microsoft documented dependency chain or none of the
    // extra packages; do not partially enable StorageWMI on a missing ADK.
    public static bool CanIncludeStorageWmi(WinPeInternational image,WinPePackage[] installed,Func<WinPeCab,bool> available)=>
        Missing(image,installed,true).Where(c=>c.Component!="WMI"&&c.Component!="NetFX").All(available);

    public static Version ValidateCab(string output,WinPeCab cab,Version imageVersion,Version? neutralVersion)
    {
        var identities=Values(output,"Package Identity");
        var applicability=Values(output,"Applicable");
        if(identities.Length!=1||applicability.Length!=1||applicability[0]!="Yes")
            throw new InvalidDataException("ADK package applicability not confirmed by DISM.");
        var package=ParseIdentity(identities[0],"");
        if(package is null||package.Component!=cab.Component||package.Language!=cab.Language||
            !SameBuild(package.Version,imageVersion)||
            (cab.Language!=""&&(neutralVersion is null||neutralVersion!=package.Version)))
            throw new InvalidDataException("ADK package identity, build or language version mismatch.");
        return package.Version;
    }
}
