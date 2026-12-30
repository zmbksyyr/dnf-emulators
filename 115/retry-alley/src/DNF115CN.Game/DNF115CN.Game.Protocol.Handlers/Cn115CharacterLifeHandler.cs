using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115CharacterLifeHandler(ushort opcode, ICharacterStore characters, Cn115Inventory inventory, SqliteCashShopStore cash, Cn115CashShopCatalog catalog, Cn115CashBalanceHandler balances, SqliteAdventureStore adventures, IProtocolLog log, Func<uint, bool?>? mapCanRebirth = null, Cn115LegionPreparation? legions = null, Cn115RaidPreparation? raids = null, Cn115TotalWarPreparation? totalWar = null, Cn115MeisterPreparation? meister = null, Cn115CastlePreparation? castle = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long account = default(long);
		long id = default(long);
		int num2;
		if (c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				int num;
				if (accountId.HasValue)
				{
					id = accountId.GetValueOrDefault();
					num = 1;
				}
				else
				{
					num = 0;
				}
				num2 = ((num == 0) ? 1 : 0);
				goto IL_00e0;
			}
		}
		num2 = 1;
		goto IL_00e0;
		IL_00e0:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			bool flag2 = ((id < 1 || id > 65535) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return;
		}
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(account, id);
		if ((object)character == null)
		{
			return;
		}
		bool durableEffectCommitted = false;
        bool sacredAuto = false;
        bool sacredRatioSent = false;
        SacredBlessing? sacredExpected = null;
		try
		{
			if (frame.Length != ((opcode == 40) ? 29 : 21))
			{
				await Reject("request size");
				return;
			}
			byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			QuestAdventureState run = c.QuestAdventure;
			if (run == null || !run.Loaded || run.Settled || run.Clear || run.DeferredLayerMove || c.WeiyangRecoveryPending)
			{
				await Reject("no loaded active dungeon");
				return;
			}
			DungeonCharacterLife life = run.Life;
			if ((object)life != null && life.Character != id)
			{
				await Reject("run owner");
				return;
			}
			string item = $"{opcode}:" + Convert.ToHexString(SHA256.HashData(frame.Span));
			if (opcode == 40)
			{
				var (x, y) = CharacterLifeCn115.Death(array);
				if (run.LifeRequests.Contains(item))
				{
					return;
				}
				DungeonCharacterLife life2 = run.Life;
				DungeonCharacterLife life3 = (((object)life2 != null && life2.Dead) ? life2 : new DungeonCharacterLife(id, checked((run.Life?.Generation ?? 0) + 1), Dead: true, x, y));
				if (run.Life != life3 && run.Legion != null)
				{
					(legions ?? throw new InvalidDataException("Legion life service is unavailable")).RecordDeath(c, run, life3);
				}
				if (run.Life != life3 && run.Raid != null)
				{
					(raids ?? throw new InvalidDataException("Raid life service is unavailable")).RecordDeath(c, run, life3);
				}
				if (run.Life != life3 && run.TotalWar != null)
				{
					(totalWar ?? throw new InvalidDataException("Total War life service is unavailable")).RecordDeath(c, run, life3);
				}
				if (run.Life != life3 && run.Meister != null)
				{
					(meister ?? throw new InvalidDataException("Laboratory life service is unavailable")).RecordDeath(c, run, life3);
				}
				if (run.Life != life3 && run.Castle != null)
				{
					(castle ?? throw new InvalidDataException("Castle life service is unavailable")).RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Seon?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Oculus?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.BlackPurgatory?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Tayberrs?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Assault?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Arbitrator?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.AsrahanLibrary?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.AsrahanScriptorium?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.SpiritHeaven?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Origin?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Grief?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Grave?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Dazzlement?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Storm?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.AsrahanPre?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.RubyCurse?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Watcher?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3)
				{
					run.Inflorescence?.Preparation.RecordDeath(c, run, life3);
				}
				if (run.Life != life3 && run.Profile.IsWeiyang)
				{
					if (!adventures.Save(account, id, run.Checkpoint(closed: false, delegate(QuestAdventureState r)
					{
						r.Life = life3;
					})))
					{
						RestoreCommittedWeiyang();
						await Reject("death checkpoint conflict");
						return;
					}
					durableEffectCommitted = true;
					run.Revision++;
				}
				run.Life = life3;
				run.LifeRequests.Add(item);
				if (run.Legion != null)
				{
					await legions.NotifyLifeAsync(c, run, life3, ct);
				}
				else if (run.Raid != null)
				{
					await raids.NotifyLifeAsync(c, run, life3, ct);
				}
				else if (run.TotalWar != null)
				{
					await totalWar.NotifyLifeAsync(c, run, life3, ct);
				}
				else if (run.Meister != null)
				{
					await meister.NotifyLifeAsync(c, run, life3, ct);
				}
				else if (run.Castle != null)
				{
					await castle.NotifyLifeAsync(c, run, life3, ct);
				}
				else
				{
					SeonBattle seon = run.Seon;
					if (seon != null)
					{
						await seon.Preparation.NotifyLifeAsync(c, run, life3, ct);
					}
					else
					{
						OculusBattle oculus = run.Oculus;
						if (oculus != null)
						{
							await oculus.Preparation.NotifyLifeAsync(c, run, life3, ct);
						}
						else
						{
							BlackPurgatoryBattle blackPurgatory = run.BlackPurgatory;
							if (blackPurgatory != null)
							{
								await blackPurgatory.Preparation.NotifyLifeAsync(c, run, life3, ct);
							}
							else
							{
								TayberrsBattle tayberrs = run.Tayberrs;
								if (tayberrs != null)
								{
									await tayberrs.Preparation.NotifyLifeAsync(c, run, life3, ct);
								}
								else
								{
									AssaultBattle assault = run.Assault;
									if (assault != null)
									{
										await assault.Preparation.NotifyLifeAsync(c, run, life3, ct);
									}
									else
									{
										ArbitratorBattle arbitrator = run.Arbitrator;
										if (arbitrator != null)
										{
											await arbitrator.Preparation.NotifyLifeAsync(c, run, life3, ct);
										}
										else
										{
											AsrahanLibraryBattle asrahanLibrary = run.AsrahanLibrary;
											if (asrahanLibrary != null)
											{
												await asrahanLibrary.Preparation.NotifyLifeAsync(c, run, life3, ct);
											}
											else
											{
												AsrahanScriptoriumBattle asrahanScriptorium = run.AsrahanScriptorium;
												if (asrahanScriptorium != null)
												{
													await asrahanScriptorium.Preparation.NotifyLifeAsync(c, run, life3, ct);
												}
												else
												{
													SpiritHeavenBattle spiritHeaven = run.SpiritHeaven;
													if (spiritHeaven != null)
													{
														await spiritHeaven.Preparation.NotifyLifeAsync(c, run, life3, ct);
													}
													else
													{
														OriginBattle origin = run.Origin;
														if (origin != null)
														{
															await origin.Preparation.NotifyLifeAsync(c, run, life3, ct);
														}
														else
														{
															GriefBattle grief = run.Grief;
															if (grief != null)
															{
																await grief.Preparation.NotifyLifeAsync(c, run, life3, ct);
															}
															else
															{
																GraveBattle grave = run.Grave;
																if (grave != null)
																{
																	await grave.Preparation.NotifyLifeAsync(c, run, life3, ct);
																}
																else
																{
																	DazzlementBattle dazzlement = run.Dazzlement;
																	if (dazzlement != null)
																	{
																		await dazzlement.Preparation.NotifyLifeAsync(c, run, life3, ct);
																	}
																	else
																	{
																		StormBattle storm = run.Storm;
																		if (storm != null)
																		{
																			await storm.Preparation.NotifyLifeAsync(c, run, life3, ct);
																		}
																		else
																		{
																			AsrahanPreBattle asrahanPre = run.AsrahanPre;
																			if (asrahanPre != null)
																			{
																				await asrahanPre.Preparation.NotifyLifeAsync(c, run, life3, ct);
																			}
																			else
																			{
																				RubyCurseBattle rubyCurse = run.RubyCurse;
																				if (rubyCurse != null)
																				{
																					await rubyCurse.Preparation.NotifyLifeAsync(c, run, life3, ct);
																				}
																				else
																				{
																					WatcherBattle watcher = run.Watcher;
																					if (watcher != null)
																					{
																						await watcher.Preparation.NotifyLifeAsync(c, run, life3, ct);
																					}
																					else
																					{
																						InflorescenceBattle inflorescence = run.Inflorescence;
																						if (inflorescence == null)
																						{
																							await Send(0, 32, CharacterLifeCn115.State((ushort)id, alive: false, life3.X, life3.Y));
																						}
																						else
																						{
																							await inflorescence.Preparation.NotifyLifeAsync(c, run, life3, ct);
																						}
																					}
																				}
																			}
																		}
																	}
																}
															}
														}
													}
												}
											}
										}
									}
								}
							}
						}
					}
				}
				log.Write(ProtocolLogLevel.Info, "REVIVE", $"Death character={id} dungeon={run.Profile.Id} map={run.CurrentRoom.Map.MapId} generation={life3.Generation} position={life3.X},{life3.Y}", c.ConnectionId);
				sacredExpected=inventory.PersistenceStore.ReadSacredBlessing(account,id);
                sacredAuto=sacredExpected?.Active(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())==true
                    && sacredExpected.RunId==run.RunId && Cn115SacredBlessing.DungeonAllowed(run.Profile.Id);
                if(!sacredAuto)return;
			}
			DungeonCharacterLife dead;
			InventoryItemRecord coin;
			DungeonCharacterLife alive;
			byte[] body;
			byte[] response;
			CashShopResult result;
			if (sacredAuto || CharacterLifeCn115.Actor(array) == id)
			{
				dead = run.Life;
				if ((object)dead != null && dead.Dead && (sacredAuto || !run.LifeRequests.Contains(item)))
				{
					SpecialDungeonCheckpoint specialDungeon = ((run.Legion == null) ? null : (legions ?? throw new InvalidDataException("Legion life service is unavailable")).PrepareRevive(c, run, dead));
					if (run.Raid != null)
					{
						specialDungeon = (raids ?? throw new InvalidDataException("Raid life service is unavailable")).PrepareRevive(c, run, dead);
					}
					if (run.TotalWar != null)
					{
						specialDungeon = (totalWar ?? throw new InvalidDataException("Total War life service is unavailable")).PrepareRevive(c, run, dead);
					}
					if (run.Meister != null)
					{
						specialDungeon = (meister ?? throw new InvalidDataException("Laboratory life service is unavailable")).PrepareRevive(c, run, dead);
					}
					if (run.Castle != null)
					{
						specialDungeon = (castle ?? throw new InvalidDataException("Castle life service is unavailable")).PrepareRevive(c, run, dead);
					}
					SeonBattle seon2 = run.Seon;
					if (seon2 != null)
					{
						specialDungeon = seon2.Preparation.PrepareRevive(c, run, dead);
					}
					OculusBattle oculus2 = run.Oculus;
					if (oculus2 != null)
					{
						specialDungeon = oculus2.Preparation.PrepareRevive(c, run, dead);
					}
					BlackPurgatoryBattle blackPurgatory2 = run.BlackPurgatory;
					if (blackPurgatory2 != null)
					{
						specialDungeon = blackPurgatory2.Preparation.PrepareRevive(c, run, dead);
					}
					TayberrsBattle tayberrs2 = run.Tayberrs;
					if (tayberrs2 != null)
					{
						specialDungeon = tayberrs2.Preparation.PrepareRevive(c, run, dead);
					}
					AssaultBattle assault2 = run.Assault;
					if (assault2 != null)
					{
						specialDungeon = assault2.Preparation.PrepareRevive(c, run, dead);
					}
					ArbitratorBattle arbitrator2 = run.Arbitrator;
					if (arbitrator2 != null)
					{
						specialDungeon = arbitrator2.Preparation.PrepareRevive(c, run, dead);
					}
					AsrahanLibraryBattle asrahanLibrary2 = run.AsrahanLibrary;
					if (asrahanLibrary2 != null)
					{
						specialDungeon = asrahanLibrary2.Preparation.PrepareRevive(c, run, dead);
					}
					AsrahanScriptoriumBattle asrahanScriptorium2 = run.AsrahanScriptorium;
					if (asrahanScriptorium2 != null)
					{
						specialDungeon = asrahanScriptorium2.Preparation.PrepareRevive(c, run, dead);
					}
					SpiritHeavenBattle spiritHeaven2 = run.SpiritHeaven;
					if (spiritHeaven2 != null)
					{
						specialDungeon = spiritHeaven2.Preparation.PrepareRevive(c, run, dead);
					}
					OriginBattle origin2 = run.Origin;
					if (origin2 != null)
					{
						specialDungeon = origin2.Preparation.PrepareRevive(c, run, dead);
					}
					GriefBattle grief2 = run.Grief;
					if (grief2 != null)
					{
						specialDungeon = grief2.Preparation.PrepareRevive(c, run, dead);
					}
					GraveBattle grave2 = run.Grave;
					if (grave2 != null)
					{
						specialDungeon = grave2.Preparation.PrepareRevive(c, run, dead);
					}
					DazzlementBattle dazzlement2 = run.Dazzlement;
					if (dazzlement2 != null)
					{
						specialDungeon = dazzlement2.Preparation.PrepareRevive(c, run, dead);
					}
					StormBattle storm2 = run.Storm;
					if (storm2 != null)
					{
						specialDungeon = storm2.Preparation.PrepareRevive(c, run, dead);
					}
					AsrahanPreBattle asrahanPre2 = run.AsrahanPre;
					if (asrahanPre2 != null)
					{
						specialDungeon = asrahanPre2.Preparation.PrepareRevive(c, run, dead);
					}
					RubyCurseBattle rubyCurse2 = run.RubyCurse;
					if (rubyCurse2 != null)
					{
						specialDungeon = rubyCurse2.Preparation.PrepareRevive(c, run, dead);
					}
					WatcherBattle watcher2 = run.Watcher;
					if (watcher2 != null)
					{
						specialDungeon = watcher2.Preparation.PrepareRevive(c, run, dead);
					}
					InflorescenceBattle inflorescence2 = run.Inflorescence;
					if (inflorescence2 != null)
					{
						specialDungeon = inflorescence2.Preparation.PrepareRevive(c, run, dead);
					}
					bool? flag3 = run.CurrentRoom.CanRebirth ?? mapCanRebirth?.Invoke(run.CurrentRoom.Map.MapId);
					if (flag3 != true && (flag3 != false || run.Raid == null || !(raids?.UsesPreyBattleCoins(c, run) ?? false)))
					{
						await Reject("map forbids rebirth or has no verified rule");
						return;
					}
                    if(sacredAuto)
                    {
                        dead=run.Life;
                        alive=dead with {Dead=false};
                        body=CharacterLifeCn115.SacredRevive((ushort)id);
                        response=CharacterLifeCn115.Success((ushort)id);
                        coin=null;result=new CashShopResult(CashShopStatus.Applied,0L);
                        if(!inventory.PersistenceStore.RedeemSacredBlessing(account,id,sacredExpected!,run.RunId,dead.Generation,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            run.Profile.IsWeiyang?run.Checkpoint(closed:false,r=>r.Life=alive):null,specialDungeon))
                        {
                            if(run.Profile.IsWeiyang)RestoreCommittedWeiyang();
                            await Reject("sacred blessing state conflict");return;
                        }
                        durableEffectCommitted=true;run.Life=alive;
                        if(run.Profile.IsWeiyang)run.Revision++;
                        goto IL_2aa3;
                    }
					Cn115CashShopCatalog.Product product = catalog.Find(100004u);
					if ((object)product == null || product.Item != 1 || product.Count != 1 || !(product.Section == "coin") || product.Cash <= 0 || product.Gold != 0L || product.PointsOnly || product.Restriction != null)
					{
						await Reject("single-coin price unavailable");
						return;
					}
					coin = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, 1));
					alive = dead with
					{
						Dead = false
					};
					body = CharacterLifeCn115.State((ushort)id, alive: true, dead.X, dead.Y);
					response = CharacterLifeCn115.Success((ushort)id);
					result = cash.Revive(account, id, $"revive:{run.RunId}:{dead.Generation}", coin, product.Commodity, product.Cash, run.Profile.IsWeiyang ? run.Checkpoint(closed: false, delegate(QuestAdventureState r)
					{
						r.Life = alive;
					}) : null, specialDungeon, c.GmUsage?.Prepare(c, revive: true));
					CashShopStatus status = result.Status;
					if ((uint)status > 1u)
					{
						if (run.Profile.IsWeiyang && result.Status == CashShopStatus.InventoryConflict)
						{
							RestoreCommittedWeiyang();
						}
						await Reject(result.Status.ToString());
						return;
					}
					durableEffectCommitted = true;
					if (run.Profile.IsWeiyang && result.Status == CashShopStatus.Replayed)
					{
						QuestAdventureState questAdventureState = RestoreCommittedWeiyang();
						if (questAdventureState != null && questAdventureState.Loaded && !questAdventureState.Clear && !questAdventureState.Settled)
						{
							DungeonCharacterLife life4 = questAdventureState.Life;
							if ((object)life4 != null && !life4.Dead && !(questAdventureState.RunId != run.RunId) && questAdventureState.Life.Generation == dead.Generation)
							{
								run = questAdventureState;
								alive = questAdventureState.Life;
								body = CharacterLifeCn115.State((ushort)id, alive: true, alive.X, alive.Y);
								goto IL_2aa3;
							}
						}
						await Reject("revive receipt belongs to a closed run or another death generation");
						return;
					}
					run.Life = alive;
					if (run.Profile.IsWeiyang)
					{
						run.Revision++;
					}
					goto IL_2aa3;
				}
			}
			await Reject("no matching pending death or repeated request");
			return;
			IL_2aa3:
			run.LifeRequests.Add(item);
			if (run.Legion != null)
			{
				await legions.NotifyLifeAsync(c, run, alive, ct);
			}
			else if (run.Raid != null)
			{
				await raids.NotifyLifeAsync(c, run, alive, ct);
			}
			else if (run.TotalWar != null)
			{
				await totalWar.NotifyLifeAsync(c, run, alive, ct);
			}
			else if (run.Meister != null)
			{
				await meister.NotifyLifeAsync(c, run, alive, ct);
			}
			else if (run.Castle != null)
			{
				await castle.NotifyLifeAsync(c, run, alive, ct);
			}
			else
			{
				SeonBattle seon3 = run.Seon;
				if (seon3 != null)
				{
					await seon3.Preparation.NotifyLifeAsync(c, run, alive, ct);
				}
				else
				{
					OculusBattle oculus3 = run.Oculus;
					if (oculus3 != null)
					{
						await oculus3.Preparation.NotifyLifeAsync(c, run, alive, ct);
					}
					else
					{
						BlackPurgatoryBattle blackPurgatory3 = run.BlackPurgatory;
						if (blackPurgatory3 != null)
						{
							await blackPurgatory3.Preparation.NotifyLifeAsync(c, run, alive, ct);
						}
						else
						{
							TayberrsBattle tayberrs3 = run.Tayberrs;
							if (tayberrs3 != null)
							{
								await tayberrs3.Preparation.NotifyLifeAsync(c, run, alive, ct);
							}
							else
							{
								AssaultBattle assault3 = run.Assault;
								if (assault3 != null)
								{
									await assault3.Preparation.NotifyLifeAsync(c, run, alive, ct);
								}
								else
								{
									ArbitratorBattle arbitrator3 = run.Arbitrator;
									if (arbitrator3 != null)
									{
										await arbitrator3.Preparation.NotifyLifeAsync(c, run, alive, ct);
									}
									else
									{
										AsrahanLibraryBattle asrahanLibrary3 = run.AsrahanLibrary;
										if (asrahanLibrary3 != null)
										{
											await asrahanLibrary3.Preparation.NotifyLifeAsync(c, run, alive, ct);
										}
										else
										{
											AsrahanScriptoriumBattle asrahanScriptorium3 = run.AsrahanScriptorium;
											if (asrahanScriptorium3 != null)
											{
												await asrahanScriptorium3.Preparation.NotifyLifeAsync(c, run, alive, ct);
											}
											else
											{
												SpiritHeavenBattle spiritHeaven3 = run.SpiritHeaven;
												if (spiritHeaven3 != null)
												{
													await spiritHeaven3.Preparation.NotifyLifeAsync(c, run, alive, ct);
												}
												else
												{
													OriginBattle origin3 = run.Origin;
													if (origin3 != null)
													{
														await origin3.Preparation.NotifyLifeAsync(c, run, alive, ct);
													}
													else
													{
														GriefBattle grief3 = run.Grief;
														if (grief3 != null)
														{
															await grief3.Preparation.NotifyLifeAsync(c, run, alive, ct);
														}
														else
														{
															GraveBattle grave3 = run.Grave;
															if (grave3 != null)
															{
																await grave3.Preparation.NotifyLifeAsync(c, run, alive, ct);
															}
															else
															{
																DazzlementBattle dazzlement3 = run.Dazzlement;
																if (dazzlement3 != null)
																{
																	await dazzlement3.Preparation.NotifyLifeAsync(c, run, alive, ct);
																}
																else
																{
																	StormBattle storm3 = run.Storm;
																	if (storm3 != null)
																	{
																		await storm3.Preparation.NotifyLifeAsync(c, run, alive, ct);
																	}
																	else
																	{
																		AsrahanPreBattle asrahanPre3 = run.AsrahanPre;
																		if (asrahanPre3 != null)
																		{
																			await asrahanPre3.Preparation.NotifyLifeAsync(c, run, alive, ct);
																		}
																		else
																		{
																			RubyCurseBattle rubyCurse3 = run.RubyCurse;
																			if (rubyCurse3 != null)
																			{
																				await rubyCurse3.Preparation.NotifyLifeAsync(c, run, alive, ct);
																			}
																			else
																			{
																				WatcherBattle watcher3 = run.Watcher;
																				if (watcher3 != null)
																				{
																					await watcher3.Preparation.NotifyLifeAsync(c, run, alive, ct);
																				}
																				else
																				{
																					InflorescenceBattle inflorescence3 = run.Inflorescence;
																					if (inflorescence3 == null)
																					{
																						await Send(0, 32, body);
                                                                                        sacredRatioSent = sacredAuto;
																					}
																					else
																					{
																						await inflorescence3.Preparation.NotifyLifeAsync(c, run, alive, ct);
																					}
																				}
																			}
																		}
																	}
																}
															}
														}
													}
												}
											}
										}
									}
								}
							}
						}
					}
				}
			}
            if(sacredAuto)
            {
                if(!sacredRatioSent)await Send(0,32,body);
                log.Write(ProtocolLogLevel.Info,"REVIVE",$"Sacred blessing revived character={id} dungeon={run.Profile.Id} generation={dead.Generation} hpPermille=333",c.ConnectionId);
                return;
            }
			await Send(1, 41, response);
			byte[] array2 = new byte[212];
			BinaryPrimitives.WriteInt16LittleEndian(array2, 1);
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), 1u);
			InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, 1) && i.Item == 1);
			if ((object)inventoryItemRecord != null)
			{
				array2 = inventoryItemRecord.State;
			}
			await Send(0, 14, CharacterLifeCn115.CoinUpdate(array2));
			await balances.SendAsync(c, account, ct);
			log.Write(ProtocolLogLevel.Info, "REVIVE", $"Revived character={id} dungeon={run.Profile.Id} generation={dead.Generation} payment={(((object)coin != null && BinaryPrimitives.ReadUInt32LittleEndian(coin.State.AsSpan(6)) != 0) ? "coin" : "cash")} result={result.Status}", c.ConnectionId);
		}
		catch (Exception ex) when (((Func<bool>)delegate
		{
			// Could not convert BlockContainer to single expression
			flag = !durableEffectCommitted;
			if (flag)
			{
				flag = ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false);
			}
			return flag;
		}).Invoke())
		{
			await Reject((ex is SqliteException ex2) ? $"sqlite={ex2.SqliteErrorCode}" : ex.Message);
		}
		async Task Reject(string reason)
		{
			log.Write(ProtocolLogLevel.Warn, "REVIVE", $"Rejected character={id}: {reason}; no payment", c.ConnectionId);
			if (opcode == 41)
			{
				await Send(1, 41, CharacterLifeCn115.Failure());
			}
		}
		QuestAdventureState? RestoreCommittedWeiyang()
		{
			SavedAdventure savedAdventure = adventures.Find(account, id);
			return c.QuestAdventure = (((object)savedAdventure == null || savedAdventure.Closed) ? null : QuestAdventureState.Restore(savedAdventure));
		}
		Task Send(byte category, ushort op, byte[] array3)
		{
			return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, array3, encrypt: true)), "CN115 character life", ct);
		}
	}
}
