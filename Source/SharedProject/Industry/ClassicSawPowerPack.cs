using System;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Industry;

// Condition is the only persistent charge store. The native inventory and item own its replication.
public sealed class ClassicSawPowerPack : ItemComponent
{
    internal const float EnergyPerCondition = 495f; // kW s
    internal const float MotorLoad = 825f;
    internal const string Id = "classicsawpowerpack";
    private float elapsed;

    public ClassicSawPowerPack(Item item, ContentXElement element) : base(item,element) => IsActive = true;

    public override void Update(float deltaTime, Camera cam)
    {
        if (GameMain.NetworkMember?.IsClient == true || Item.Condition >= Item.MaxCondition ||
            Item.Container is not {} dock || dock.Prefab.Identifier != "chargingdock" || dock.Condition <= 0 ||
            dock.GetComponent<Powered>() is not { IsActive:true } power || power.Voltage < .55f)
        {
            elapsed = 0;
            return;
        }
        elapsed += deltaTime;
        if (elapsed < .25f) return;
        // The dock already draws power. Divide its rated supply among all occupied slots.
        var slots = dock.OwnInventory;
        int occupied = 0;
        for (int i=0;i<slots.Capacity;i++) if (!slots.IsSlotEmpty(i)) occupied++;
        float supplied = Math.Min(1f,power.Voltage)*power.PowerConsumption / Math.Max(1,occupied);
        Item.Condition += supplied * Math.Min(elapsed,.5f) / EnergyPerCondition;
        elapsed = 0;
    }
}

[HarmonyPatch(typeof(ItemContainer),MethodType.Constructor,new[]{typeof(Item),typeof(ContentXElement)})]
internal static class SawPackSocket
{
    static void Prefix(Item item, ref ContentXElement element)
    {
        string id=item.Prefab.Identifier.Value;
        if (id!="chargingdock" && id!="coilgunloader") return;
        // Add one accepted item on this instance. Leave vanilla slots, ammo filters and effects intact.
        var copy=new XElement(element.Element);
        copy.Add(new XElement("Containable",new XAttribute("items",ClassicSawPowerPack.Id)));
        element=new ContentXElement(element.ContentPackage,copy);
    }
}
