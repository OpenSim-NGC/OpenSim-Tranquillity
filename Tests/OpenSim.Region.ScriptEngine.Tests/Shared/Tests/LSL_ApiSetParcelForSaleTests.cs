/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Interfaces;
using OpenSim.Region.ScriptEngine.Shared;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Tests.Common;

using LSL_Integer = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLInteger;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// llSetParcelForSale refuses without PERMISSION_PRIVILEGED_LAND_ACCESS
/// granted by the object owner, and with malformed option lists.
/// </summary>
public class LSL_ApiSetParcelForSaleTests
{
    private sealed class StubEngine : IScriptEngine
    {
        public StubEngine(Scene world) => World = world;
        public Scene World { get; }
        public IScriptModule ScriptModule => null;
        public IConfig Config => new IniConfigSource().AddConfig("XEngine");
        public IConfigSource ConfigSource => new IniConfigSource();
        public string ScriptEngineName => "Stub";
        public string ScriptEnginePath => "";
        public string ScriptClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string ScriptBaseClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string[] ScriptReferencedAssemblies => null;
        public ParameterInfo[] ScriptBaseClassParameters => null;
        public IScriptWorkItem QueueEventHandler(object parms) => null;
        public void CancelScriptEvent(UUID itemID, string eventName) { }
        public bool PostScriptEvent(UUID itemID, EventParams parms) => false;
        public bool PostObjectEvent(uint localID, EventParams parms) => false;
        public bool PostObjectLinksetDataEvent(uint localID, int action, ReadOnlySpan<char> name, ReadOnlySpan<char> value) => false;
        public DetectParams GetDetectParams(UUID item, int number) => null;
        public void SetMinEventDelay(UUID itemID, double delay) { }
        public int GetStartParameter(UUID itemID) => 0;
        public void SetScriptState(UUID itemID, bool state, bool self) { }
        public bool GetScriptState(UUID itemID) => true;
        public void SetState(UUID itemID, string newState) { }
        public void ApiResetScript(UUID itemID) { }
        public void ResetScript(UUID itemID) { }
        public IScriptApi GetApi(UUID itemID, string name) => null;
        public void SleepScript(UUID itemID, int delay) { }
    }

    private static (LSL_Api api, TaskInventoryItem item, SceneObjectPart part) MakeApi()
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        // The script's owner must own the parcel under it for the permission
        // check to pass, so align the object owner with the land owner.
        UUID landOwner = scene.LandChannel.GetLandObject(part.AbsolutePosition).LandData.OwnerID;
        part.OwnerID = landOwner;
        var item = new TaskInventoryItem { ItemID = UUID.Random(), PermsGranter = landOwner, PermsMask = 0 };
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part, item);
        return (api, item, part);
    }

    [Fact]
    public void llSetParcelForSale_NoPrivilegedLandAccess_ReturnsNoPermissions()
    {
        (LSL_Api api, _, _) = MakeApi();

        int result = api.llSetParcelForSale(new LSL_Integer(1),
            new LSL_List(new LSL_Integer(ScriptBaseClass.PARCEL_SALE_PRICE), new LSL_Integer(100)));

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS, result);
    }

    [Fact]
    public void llSetParcelForSale_OddLengthOptions_ReturnsBadParams()
    {
        (LSL_Api api, TaskInventoryItem item, _) = MakeApi();
        item.PermsMask = ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS;

        int result = api.llSetParcelForSale(new LSL_Integer(1),
            new LSL_List(new LSL_Integer(ScriptBaseClass.PARCEL_SALE_PRICE)));

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS, result);
    }

    [Fact]
    public void llSetParcelForSale_UnknownOptionKey_ReturnsBadParams()
    {
        (LSL_Api api, TaskInventoryItem item, _) = MakeApi();
        item.PermsMask = ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS;

        int result = api.llSetParcelForSale(new LSL_Integer(1),
            new LSL_List(new LSL_Integer(99), new LSL_Integer(100)));

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS, result);
    }

    // ── a parcel of the land module, with the object the script is in on it ────

    private static readonly UUID Seller = TestHelpers.ParseTail(0x1);
    private static readonly UUID Buyer = TestHelpers.ParseTail(0x2);

    private sealed class SaleRig
    {
        public readonly Scene Scene = new SceneHelpers().SetupScene();
        public readonly ILandObject Parcel;
        public readonly LSL_Api Api = new();
        public readonly List<uint> ObjectsSold = new();
        public readonly SceneObjectGroup Object;
        public LandData Land => Parcel.LandData;

        public SaleRig()
        {
            LandManagementModule module = new();
            SceneHelpers.SetupSceneModules(Scene, module);
            // Without a permissions module every user counts as an administrator; here nobody is one.
            Scene.Permissions.OnIsAdministrator += _ => false;
            Scene.RegisterModuleInterface(StubProxy.Create<IBuySellModule>((method, args) =>
            {
                if (method.Name == nameof(IBuySellModule.BuyObject))
                    ObjectsSold.Add((uint)args[2]);
                return (false, null);
            }));
            ILandObject lo = new LandObject(Seller, false, Scene);
            lo.SetLandBitmap(lo.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
            Parcel = module.AddLandObject(lo);
            Object = SceneHelpers.AddSceneObject(Scene, "for sale", Seller);
            SceneHelpers.AddScenePresence(Scene, Buyer);

            Api.Initialize(new StubEngine(Scene), Object.RootPart, new TaskInventoryItem
            {
                ItemID = UUID.Random(), PermsGranter = Seller, PermsMask = ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS
            });
        }

        public int Sell(params object[] options) => Api.llSetParcelForSale(new LSL_Integer(1), new LSL_List(options));

        public bool Has(ParcelFlags flag) => (Land.Flags & (uint)flag) != 0;
    }

    private static LSL_Integer I(int i) => new(i);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void llSetParcelForSale_TheObjectsAreSoldWithTheLandOnlyWhenAsked(bool withObjects)
    {
        SaleRig rig = new();
        if (!withObjects)
            rig.Land.Flags |= (uint)ParcelFlags.SellParcelObjects;   // left by an earlier sale

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_OK, rig.Sell(I(ScriptBaseClass.PARCEL_SALE_PRICE), I(100),
            I(ScriptBaseClass.PARCEL_SALE_OBJECTS), I(withObjects ? 1 : 0)));
        Assert.True(rig.Has(ParcelFlags.ForSale));
        Assert.Equal(100, rig.Land.SalePrice);

        rig.Parcel.UpdateLandSold(Buyer, UUID.Zero, false, 0, 100, rig.Land.Area);

        Assert.Equal(Buyer, rig.Land.OwnerID);
        Assert.Equal(withObjects ? [rig.Object.LocalId] : new List<uint>(), rig.ObjectsSold);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void llSetParcelForSale_FalseClearsTheTermsWhateverTheOptions(bool badOptions)
    {
        SaleRig rig = new();
        Assert.Equal(ScriptBaseClass.PARCEL_SALE_OK, rig.Sell(I(ScriptBaseClass.PARCEL_SALE_PRICE), I(100),
            I(ScriptBaseClass.PARCEL_SALE_AGENT), new LSL_Types.LSLString(Buyer.ToString()), I(ScriptBaseClass.PARCEL_SALE_OBJECTS), I(1)));
        Assert.Equal(Buyer, rig.Land.AuthBuyerID);

        LSL_List options = badOptions ? new LSL_List(I(99)) : new LSL_List();
        Assert.Equal(ScriptBaseClass.PARCEL_SALE_OK, (int)rig.Api.llSetParcelForSale(I(0), options));

        Assert.False(rig.Has(ParcelFlags.ForSale));
        Assert.False(rig.Has(ParcelFlags.SellParcelObjects));
        Assert.Equal(0, rig.Land.SalePrice);
        Assert.Equal(UUID.Zero, rig.Land.AuthBuyerID);
    }

    [Theory]
    [InlineData(ScriptBaseClass.PARCEL_SALE_PRICE)]
    [InlineData(ScriptBaseClass.PARCEL_SALE_OBJECTS)]
    public void llSetParcelForSale_AFloatOrStringForAnIntegerOption_ReturnsBadParams(int option)
    {
        SaleRig rig = new();

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS, rig.Sell(I(option), new LSL_Types.LSLFloat(0.9),
            I(ScriptBaseClass.PARCEL_SALE_AGENT), new LSL_Types.LSLString(Buyer.ToString())));
        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS, rig.Sell(I(option), new LSL_Types.LSLString("5"),
            I(ScriptBaseClass.PARCEL_SALE_AGENT), new LSL_Types.LSLString(Buyer.ToString())));
        Assert.False(rig.Has(ParcelFlags.ForSale));
    }

    [Fact]
    public void llSetParcelForSale_WithoutAPriceOrABuyer_ReturnsInvalidPrice()
    {
        SaleRig rig = new();

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_INVALID_PRICE, rig.Sell());
        Assert.False(rig.Has(ParcelFlags.ForSale));
    }

    [Fact]
    public void llSetParcelForSale_WhereTheEstateAllowsNoResale_OnlyTakesOffSale()
    {
        SaleRig rig = new();
        Assert.Equal(ScriptBaseClass.PARCEL_SALE_OK, rig.Sell(I(ScriptBaseClass.PARCEL_SALE_PRICE), I(100)));
        rig.Scene.RegionInfo.EstateSettings.EstateOwner = UUID.Random();
        rig.Scene.RegionInfo.RegionSettings.AllowLandResell = false;

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS, rig.Sell(I(ScriptBaseClass.PARCEL_SALE_PRICE), I(200)));
        Assert.Equal(100, rig.Land.SalePrice);
        Assert.Equal(ScriptBaseClass.PARCEL_SALE_OK, (int)rig.Api.llSetParcelForSale(I(0), new LSL_List()));
        Assert.False(rig.Has(ParcelFlags.ForSale));
    }

    [Theory]
    [InlineData(2)] // after the grant was checked, before the parcel's owner is compared
    [InlineData(3)] // after the permission check, which reads the parcel twice
    public void llSetParcelForSale_AParcelSoldWithTheScriptsObjectIsNotListedWithTheOldOwnersGrant(int soldAtRead)
    {
        SaleRig rig = new();
        LandData data = new() { OwnerID = Seller };
        int reads = 0;
        ILandObject land = StubProxy.Create<ILandObject>((method, args) =>
        {
            if (method.Name != "get_LandData")
                return (false, null);
            if (++reads == soldAtRead)
            {
                data.OwnerID = Buyer;
                rig.Object.RootPart.OwnerID = Buyer;
            }
            return (true, data);
        });
        rig.Scene.LandChannel = StubProxy.Create<ILandChannel>((method, args) =>
            method.Name == nameof(ILandChannel.GetLandObject) ? (true, land) : (false, null));

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS, rig.Sell(I(ScriptBaseClass.PARCEL_SALE_PRICE), I(100)));

        Assert.True(reads >= soldAtRead);
        Assert.Equal(0u, data.Flags & (uint)ParcelFlags.ForSale);
    }

    [Fact]
    public void llSetParcelForSale_WithoutAParcelSaysSo()
    {
        SaleRig rig = new();
        rig.Scene.LandChannel = null;

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PARCEL, rig.Sell(I(ScriptBaseClass.PARCEL_SALE_PRICE), I(100)));
    }

    // The parcel's data is replaced after `reads` reads of it, as another thread's edit or sale would.
    private static ILandObject ReplacedAfter(int reads, LandData before, LandData after)
        => StubProxy.Create<ILandObject>((method, args) =>
            method.Name == "get_LandData" ? (true, reads-- > 0 ? before : after) : (false, null));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ScriptedParcelSale_AParcelSoldMeanwhileIsNotPutUpForSaleAgain(int reads)
    {
        SaleRig rig = new();
        LandData sold = new() { OwnerID = Buyer };
        ILandObject land = ReplacedAfter(reads, new LandData { OwnerID = Seller }, sold);

        int result = ScriptedParcelSale.Set(rig.Scene, land, Seller, true, 100, UUID.Zero, true);

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS, result);
        Assert.Equal(0u, sold.Flags & (uint)(ParcelFlags.ForSale | ParcelFlags.SellParcelObjects));
        Assert.Equal(0, sold.SalePrice);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ScriptedParcelSale_AParcelEditedMeanwhileGetsTheTerms(int reads)
    {
        SaleRig rig = new();
        LandData edited = new() { OwnerID = Seller, Name = "renamed" };
        ILandObject land = ReplacedAfter(reads, new LandData { OwnerID = Seller }, edited);

        Assert.Equal(ScriptBaseClass.PARCEL_SALE_OK, ScriptedParcelSale.Set(rig.Scene, land, Seller, true, 100, UUID.Zero, true));

        Assert.NotEqual(0u, edited.Flags & (uint)ParcelFlags.ForSale);
        Assert.Equal(100, edited.SalePrice);
    }
}
