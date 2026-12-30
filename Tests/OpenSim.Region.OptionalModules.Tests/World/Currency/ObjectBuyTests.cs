/* Copyright (c) 2026 azdesigncom
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Objects.BuySell;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Region.OptionalModules.World.Currency.Tests;

public class ObjectBuyTests : OpenSimTestCase
{
    private const int Price = 25;
    private readonly Scene scene;
    private readonly SceneObjectPart vendor;
    private readonly IClientAPI buyer;
    private readonly TestMoneyModule money = new();
    private readonly UUID assetId = UUID.Random();
    private readonly List<(UUID Object, UUID Buyer, int Amount)> notifications = new();

    public ObjectBuyTests()
    {
        scene = new SceneHelpers().SetupScene();
        new BuySellModule().AddRegion(scene);
        var account = UserAccountHelpers.CreateUserWithInventory(scene, UUID.Random());
        buyer = SceneHelpers.AddScenePresence(scene, account).ControllingClient;
        vendor = SceneHelpers.AddSceneObject(scene, "Boutique vendor", UUID.Random()).RootPart;
        vendor.ObjectSaleType = (byte)SaleType.Contents;
        TaskInventoryHelpers.AddNotecard(scene.AssetService, vendor, "Product", UUID.Random(), assetId, "Purchased contents");

        var config = new IniConfigSource();
        var economy = config.AddConfig("Economy");
        economy.Set("EconomyModule", money.Name);
        economy.Set("CurrencyServer", "http://localhost/");
        economy.Set("SellEnabled", true);
        money.Initialise(config);
        // Register the scene without starting the simulator's global HTTP callback server.
        var field = typeof(DTLNSLMoneyModule).GetField("m_sceneList", BindingFlags.Instance | BindingFlags.NonPublic);
        ((Dictionary<ulong, Scene>)field.GetValue(money)).Add(scene.RegionInfo.RegionHandle, scene);
        money.Balances.Add(buyer.AgentId, 100);
        money.OnObjectPaid += (id, agent, amount) => notifications.Add((id, agent, amount));
    }

    private void Buy(int quotedPrice, SaleType type = SaleType.Contents)
    {
        money.OnObjectBuy(buyer, buyer.AgentId, buyer.SessionId, UUID.Zero, UUID.Zero,
            vendor.LocalId, (byte)type, quotedPrice);
    }

    private List<InventoryItemBase> Delivered() =>
        UserInventoryHelpers.GetInventoryItems(scene.InventoryService, buyer.AgentId, vendor.Name + "/Product");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FreeContentsDeliveredOnce(bool sellerHasAccount)
    {
        if (sellerHasAccount)
            money.Balances.Add(vendor.OwnerID, 0);
        vendor.SalePrice = 0;
        Buy(0);
        Assert.Equal(assetId, Assert.Single(Delivered()).AssetID);
        Assert.Equal(0, money.Requests);
        Assert.Equal((vendor.UUID, buyer.AgentId, 0), Assert.Single(notifications));
    }

    [Fact]
    public void PaidSaleDebitsBuyerCreditsSellerAndDeliversOnce()
    {
        money.Balances.Add(vendor.OwnerID, 7);
        vendor.SalePrice = Price;
        Buy(Price);
        Assert.Equal(assetId, Assert.Single(Delivered()).AssetID);
        Assert.Equal(75, money.Balances[buyer.AgentId]);
        Assert.Equal(32, money.Balances[vendor.OwnerID]);
        Assert.Equal(1, money.TransferRequests);
    }

    [Theory]
    [InlineData(false, 100, 1)]
    [InlineData(true, 10, 0)]
    public void FailedPaymentDoesNotDeliver(bool sellerHasAccount, int balance, int transfers)
    {
        money.Balances[buyer.AgentId] = balance;
        if (sellerHasAccount)
            money.Balances.Add(vendor.OwnerID, 0);
        vendor.SalePrice = Price;
        Buy(Price);
        Assert.Empty(Delivered());
        Assert.Equal(balance, money.Balances[buyer.AgentId]);
        Assert.Equal(transfers, money.TransferRequests);
        Assert.Empty(notifications);
    }

    [Theory]
    [InlineData("permissions")]
    [InlineData("price")]
    [InlineData("owner")]
    [InlineData("type")]
    public void FailedDeliveryRefundsBuyerFromOriginalSellerOnce(string change)
    {
        var seller = vendor.OwnerID;
        money.Balances.Add(seller, 7);
        vendor.SalePrice = Price;
        money.AfterPayment = () =>
        {
            switch (change)
            {
                case "price": vendor.SalePrice++; break;
                case "owner": vendor.OwnerID = UUID.Random(); break;
                case "type": vendor.ObjectSaleType = (byte)SaleType.Copy; break;
                default:
                    var item = vendor.Inventory.GetInventoryItem(Assert.Single(vendor.Inventory.GetInventoryList()));
                    item.CurrentPermissions &= ~(uint)OpenSim.Framework.PermissionMask.Transfer;
                    vendor.Inventory.UpdateInventoryItem(item);
                    break;
            }
        };
        Buy(Price);
        Assert.Empty(Delivered());
        Assert.Equal(100, money.Balances[buyer.AgentId]);
        Assert.Equal(7, money.Balances[seller]);
        Assert.Equal(2, money.TransferRequests);
    }

    [Fact]
    public void ListingChangedDuringBalanceCheckIsNeverCharged()
    {
        money.Balances.Add(vendor.OwnerID, 7);
        vendor.SalePrice = Price;
        money.OnBalance = () => vendor.SalePrice++;
        Buy(Price);
        Assert.Empty(Delivered());
        Assert.Equal(0, money.TransferRequests);
    }

    [Fact]
    public void ChangedListingRequiresNewQuote()
    {
        money.Balances.Add(vendor.OwnerID, 0);
        vendor.SalePrice = Price;
        Buy(0);
        Assert.Empty(Delivered());
        Assert.Equal(0, money.Requests);
        Assert.Empty(notifications);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Price)]
    public void CopySalePlacesObjectInBuyerInventory(int price)
    {
        var seller = vendor.OwnerID;
        if (price > 0)
            money.Balances.Add(seller, 0);
        vendor.ObjectSaleType = (byte)SaleType.Copy;
        vendor.SalePrice = price;
        Buy(price, SaleType.Copy);
        var copies = UserInventoryHelpers.GetInventoryItems(scene.InventoryService, buyer.AgentId, "Objects/" + vendor.Name);
        Assert.Equal((int)AssetType.Object, Assert.Single(copies).AssetType);
        Assert.Equal(seller, vendor.OwnerID);
        Assert.Equal(100 - price, money.Balances[buyer.AgentId]);
        if (price > 0)
            Assert.Equal(price, money.Balances[seller]);
    }

    [Fact]
    public void FreeSaleRespectsContentTransferPermission()
    {
        var item = vendor.Inventory.GetInventoryItem(Assert.Single(vendor.Inventory.GetInventoryList()));
        item.CurrentPermissions &= ~(uint)OpenSim.Framework.PermissionMask.Transfer;
        vendor.Inventory.UpdateInventoryItem(item);
        vendor.SalePrice = 0;
        Buy(0);
        Assert.Empty(Delivered());
        Assert.Equal(0, money.Requests);
        Assert.Empty(notifications);
    }

    [Fact]
    public void ChangedSaleTypeDoesNotDeliver()
    {
        vendor.ObjectSaleType = (byte)SaleType.Copy;
        vendor.SalePrice = 0;
        Buy(0);
        Assert.Empty(Delivered());
        Assert.Equal(0, money.Requests);
        Assert.Empty(notifications);
    }

    private sealed class TestMoneyModule : DTLNSLMoneyModule
    {
        public Dictionary<UUID, int> Balances { get; } = new();
        public Action AfterPayment { get; set; }
        public Action OnBalance { get; set; }
        public int Requests { get; private set; }
        public int TransferRequests { get; private set; }

        protected override Hashtable genericCurrencyXMLRPCRequest(Hashtable args, string method)
        {
            Requests++;
            if (method == "GetBalance")
                OnBalance?.Invoke();
            if (method == "GetBalance")
                return new Hashtable { ["success"] = true, ["clientBalance"] = Balances[new UUID((string)args["clientUUID"])] };

            bool refund = method == "ForceTransferMoney";
            Assert.True(refund || method == "TransferMoney");
            Assert.Equal((int)(refund ? TransactionType.RefundPurchase : TransactionType.PayObject), args["transactionType"]);
            TransferRequests++;
            var sender = new UUID((string)args["senderID"]);
            var receiver = new UUID((string)args["receiverID"]);
            int amount = (int)args["amount"];
            if (!Balances.ContainsKey(receiver) || Balances[sender] < amount)
                return new Hashtable { ["success"] = false };
            Balances[sender] -= amount;
            Balances[receiver] += amount;
            if (!refund) AfterPayment?.Invoke();
            return new Hashtable { ["success"] = true };
        }
    }
}
