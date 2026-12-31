if(args.Length!=1)throw new ArgumentException("Expected output Content path");
var root=Path.GetFullPath(args[0]);
string Target(string folder,string name){
    var path=Path.Combine(root,folder);
    Directory.CreateDirectory(path);
    return Path.Combine(path,name+".png");
}
Coating.Render();
IndustryArt.Render("Map/testroom.png",Target("Industry","Industry"));
IndustryArt.Render("--destruction",Target("Industry","Destruction"));
AtmosphereArt.Render(Target("Industry","Industry"),Target("Atmospherics","Atmospherics"));
AtmosphereArt.Render("--smoke-layer",Target("Atmospherics","SmokeLayer"));
EngineeringArt.Render(".",Target("Engineering","Engineering"));
DivingArt.Render(Target("Diving","Diving"));
WinchArt.Render(Target("Diving","Winches"));
SafetyArt.Render(Target("Diving","Safety"));
TowingArt.Render(Target("Diving","Towing"));
