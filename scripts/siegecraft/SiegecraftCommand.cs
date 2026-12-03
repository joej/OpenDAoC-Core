// /siegecraft: lists the player's siege recipes in a merchant window; buying an entry starts that craft.
// The client's recipe book has no siege recipes, so this is the only way to start one without a client change.
// Drop-in server script: copy into the server's scripts folder and restart.
using System.Collections.Generic;
using System.Linq;
using DOL.Database;
using DOL.GS.Housing;
using DOL.GS.PacketHandler;

namespace DOL.GS.Commands
{
	[CmdAttribute(
		"&siegecraft",
		ePrivLevel.Player,
		"Lists the siege recipes; buy one in the window to build it",
		"/siegecraft")]
	public class SiegecraftCommandHandler : AbstractCommandHandler, ICommandHandler
	{
		// Recipe ids in window order, kept while the list may be open.
		public const string RECIPES_PROPERTY = "siegecraft_recipes";
		public const eMerchantWindowType WINDOW_TYPE = eMerchantWindowType.Normal;

		public void OnCommand(GameClient client, string[] args)
		{
			GamePlayer player = client.Player;

			if (player == null || IsSpammingCommand(player, "siegecraft"))
				return;

			List<(ushort Id, Recipe Recipe)> recipes = [];

			foreach (DbCraftedItem row in DOLDB<DbCraftedItem>.SelectObjects(DB.Column("CraftingSkillType").IsEqualTo((int) eCraftingSkill.SiegeCrafting)))
			{
				if (!ushort.TryParse(row.CraftedItemID, out ushort id))
					continue;

				Recipe recipe;

				try
				{
					recipe = RecipeDB.FindBy(id);
				}
				catch (KeyNotFoundException)
				{
					continue; // marked invalid, already logged
				}

				if (recipe?.Product == null || recipe.Product.Realm != (int) player.Realm)
					continue;

				recipes.Add((id, recipe));
			}

			if (recipes.Count == 0)
			{
				DisplayMessage(client, "There are no siege recipes for your realm.");
				return;
			}

			recipes = recipes.OrderBy(r => r.Recipe.Level).ThenBy(r => r.Recipe.Product.Name).Take(MerchantTradeItems.MAX_ITEM_IN_TRADEWINDOWS * MerchantTradeItems.MAX_PAGES_IN_TRADEWINDOWS).ToList();
			MerchantTradeItems window = new(null);

			for (int i = 0; i < recipes.Count; i++)
			{
				// A copy with no price, so the window doesn't show the product's merchant value.
				DbItemTemplate shown = new(recipes[i].Recipe.Product) { Price = 0 };
				window.AddTradeItem(i / MerchantTradeItems.MAX_ITEM_IN_TRADEWINDOWS, (eMerchantWindowSlot) (i % MerchantTradeItems.MAX_ITEM_IN_TRADEWINDOWS), shown);
			}

			player.TempProperties.SetProperty(RECIPES_PROPERTY, recipes.Select(r => r.Id).ToArray());
			client.Out.SendMerchantWindow(window, WINDOW_TYPE);
			DisplayMessage(client, "Siegecraft: buy an engine or ammo in the window to build it.");
		}
	}
}

namespace DOL.GS.PacketHandler.Client.v168
{
	// Takes buys from the /siegecraft window; everything else goes to the normal handler.
	[PacketHandler(PacketHandlerType.TCP, eClientPackets.BuyRequest, "Handles player buy, including the /siegecraft window", eClientStatus.PlayerInGame)]
	public class SiegecraftBuyRequestHandler : PlayerBuyRequestHandler
	{
		protected override void HandlePacketInternal(GameClient client, GSPacketIn packet)
		{
			GamePlayer player = client.Player;
			ushort[] recipes = player?.TempProperties.GetProperty<ushort[]>(Commands.SiegecraftCommandHandler.RECIPES_PROPERTY);

			// A targeted merchant keeps priority: its window uses the same window type.
			if (recipes != null && player.TargetObject is not (GameMerchant or GameGuardMerchant or GameItemCurrencyGuardMerchant or GameLotMarker))
			{
				long start = packet.Position;
				packet.ReadInt(); // x
				packet.ReadInt(); // y
				packet.ReadShort(); // id
				ushort itemSlot = packet.ReadShort();
				packet.ReadByte(); // count
				byte menuId = (byte) packet.ReadByte();
				packet.Position = start;

				if (menuId == (byte) Commands.SiegecraftCommandHandler.WINDOW_TYPE)
				{
					if (itemSlot < recipes.Length)
						Craft(player, recipes[itemSlot]);

					return;
				}
			}

			base.HandlePacketInternal(client, packet);
		}

		// The craft's own reasons go to the system window, away from where the player clicked,
		// so a craft that doesn't start also gets a dialog.
		private static void Craft(GamePlayer player, ushort recipeId)
		{
			bool wasCrafting = player.IsCrafting;
			player.CraftItem(recipeId);

			if (wasCrafting || player.IsCrafting)
				return;

			Recipe recipe = RecipeDB.FindBy(recipeId);
			List<string> missing = [];

			foreach (Ingredient ingredient in recipe.Ingredients)
			{
				int have = player.Inventory.GetItemRange(eInventorySlot.FirstBackpack, eInventorySlot.LastBackpack)
					.Where(item => item != null && item.Name == ingredient.Material.Name)
					.Sum(item => item.Count);

				if (have < ingredient.Count)
					missing.Add($"({ingredient.Count - have}) {ingredient.Material.Name}");
			}

			string message = missing.Count > 0
				? $"You can't build the {recipe.Product.Name}. You are missing:\n{string.Join("\n", missing)}"
				: $"You can't build the {recipe.Product.Name} right now. See the system window for the reason.";
			player.Out.SendCustomDialog(message, null);
		}
	}
}
