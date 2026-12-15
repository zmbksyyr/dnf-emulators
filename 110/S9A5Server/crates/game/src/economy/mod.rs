use crate::{
    Role,
    inventory::{Assets, BAG_MATERIAL_SLOTS, Container},
};
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, account_warehouse};
use serde::Serialize;

const WALLET_LIMIT: i64 = u32::MAX as i64;

fn checked_credit(balance: i64, amount: i64, limit: i64) -> Result<i64> {
    ensure!(amount > 0, "金币数量必须为正数");
    let gold = balance.checked_add(amount).context("金币余额超出范围")?;
    ensure!(gold <= limit, "金币余额超出上限");
    Ok(gold)
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize)]
pub struct AccountWarehouse {
    pub revision: i64,
    pub capacity: u16,
    pub gold: u32,
}

impl Assets {
    pub fn upgrade_account_warehouse(
        &mut self,
        role: &Role,
        rules: &account_warehouse::Catalog,
        items: &ItemCatalog,
        opening: bool,
    ) -> Result<()> {
        let capacity = self.account_warehouse.capacity;
        ensure!(role.level >= rules.required_level, "角色等级不足");
        ensure!(opening == (capacity == 0), "账号金库状态与请求不符");
        let stage = rules.next_stage(capacity).context("账号金库没有下一档")?;
        ensure!(stage.mall_product.is_none(), "下一档需购买商城商品");
        let fee = i64::from(stage.gold_fee);
        ensure!(self.gold >= fee, "开通或升级账号金库的金币不足");
        if let Some((template, count)) = stage.material {
            let mut stacks: Vec<_> = self
                .items
                .iter()
                .enumerate()
                .filter(|(_, item)| {
                    ((item.position.container == Container::Bag
                        && BAG_MATERIAL_SLOTS.contains(&item.position.slot))
                        || (self.shared_materials
                            && item.position.container == Container::SharedMaterial))
                        && item.metadata.is_null()
                        && items
                            .get(item.template)
                            .is_ok_and(|definition| definition.client_material == Some(template))
                })
                .map(|(index, item)| (index, item.quantity))
                .collect();
            ensure!(
                stacks
                    .iter()
                    .map(|(_, quantity)| u64::from(*quantity))
                    .sum::<u64>()
                    >= u64::from(count),
                "升级账号金库的材料不足"
            );
            let mut remaining = count;
            let mut debits = Vec::new();
            for (index, quantity) in stacks.drain(..) {
                if remaining == 0 {
                    break;
                }
                let debit = remaining.min(quantity);
                debits.push((index, debit));
                remaining -= debit;
            }
            for (index, debit) in debits.into_iter().rev() {
                self.take(index, debit)?;
            }
        }
        self.gold -= fee;
        self.account_warehouse.capacity = stage.capacity;
        Ok(())
    }

    pub fn transfer_account_gold(
        &mut self,
        role: &Role,
        rules: &account_warehouse::Catalog,
        depositing: bool,
        amount: u32,
    ) -> Result<()> {
        ensure!((1..=i32::MAX as u32).contains(&amount), "金币存取金额无效");
        ensure!(role.level >= rules.required_level, "角色等级不足");
        let warehouse = &mut self.account_warehouse;
        let stage = rules
            .stage(warehouse.capacity)
            .context("账号金库未开通或档位不可用")?;
        if depositing {
            ensure!(self.gold >= i64::from(amount), "随身金币不足");
            let gold = warehouse
                .gold
                .checked_add(amount)
                .context("账号金库金币超出范围")?;
            ensure!(gold <= stage.gold_limit, "超过账号金库金币上限");
            self.gold -= i64::from(amount);
            warehouse.gold = gold;
        } else {
            ensure!(warehouse.gold >= amount, "账号金库金币不足");
            let gold = checked_credit(
                self.gold,
                i64::from(amount),
                rules.carry_limit(role.level)?.into(),
            )?;
            self.gold = gold;
            warehouse.gold -= amount;
        }
        Ok(())
    }

    pub fn credit(&mut self, amount: i64) -> Result<()> {
        self.gold = checked_credit(self.gold, amount, WALLET_LIMIT)?;
        Ok(())
    }

    pub fn credit_pickup(&mut self, amount: u32, limit: Option<u32>) -> Result<()> {
        self.gold = checked_credit(
            self.gold,
            amount.into(),
            limit.map_or(WALLET_LIMIT, i64::from),
        )?;
        Ok(())
    }
}
