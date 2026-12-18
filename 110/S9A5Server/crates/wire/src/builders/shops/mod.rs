use crate::{Packet, a, inventory, n, parsers::shops::count_query};
use anyhow::Result;
use game::inventory::Item;
use resources::items::{ItemCatalog, ItemDefinition};

pub fn purchase_counts(body: &[u8], counts: &[Vec<(u32, u32)>; 2]) -> Result<Packet> {
    count_query(body)?;
    let mut reply = vec![1];
    append_purchase_counts(&mut reply, counts);
    reply.extend([0; 8]);
    Ok(a(707, reply))
}

pub fn purchase_count_update(counts: &[Vec<(u32, u32)>; 2]) -> Packet {
    let mut body = Vec::new();
    append_purchase_counts(&mut body, counts);
    n(1569, body)
}

fn append_purchase_counts(body: &mut Vec<u8>, counts: &[Vec<(u32, u32)>; 2]) {
    for rows in counts {
        body.extend((rows.len() as u32).to_le_bytes());
        for (template, used) in rows {
            body.extend(template.to_le_bytes());
            body.extend(used.to_le_bytes());
        }
        body.extend([0; 4]);
    }
}

pub fn bought(
    gold: i64,
    slot: u16,
    template: u32,
    increase: u32,
    item: &Item,
    definition: &ItemDefinition,
    catalog: &ItemCatalog,
) -> Result<Packet> {
    let mut body = vec![1];
    body.extend(u32::try_from(gold)?.to_le_bytes());
    // The reader consumes five balances before the inventory row.
    body.extend([0; 16]);
    if definition.ordinary_shop_equipment() {
        inventory::append_stack_or_gear(&mut body, slot, template, item, catalog);
    } else {
        inventory::append_item(&mut body, slot, template, increase);
    }
    body.extend([0; 7]);
    Ok(a(21, body))
}

pub fn sold(gold: i64, rows: &[(u16, u32)]) -> Result<Packet> {
    let mut body = vec![1];
    body.extend(u32::try_from(gold)?.to_le_bytes());
    body.extend((rows.len() as u32).to_le_bytes());
    for &(slot, quantity) in rows {
        body.push(0);
        body.extend(slot.to_le_bytes());
        body.extend(quantity.to_le_bytes());
    }
    Ok(a(22, body))
}

#[test]
fn purchase_counts_keep_character_and_account_rows_separate() {
    let rows = [vec![(42, 3)], vec![(70, 2), (81, 4)]];
    let expected = [1u32, 42, 3, 0, 2, 70, 2, 81, 4, 0]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect::<Vec<_>>();
    let update = purchase_count_update(&rows);
    assert_eq!(update, n(1569, &expected[..]));
    let query = purchase_counts(&[0; 4], &rows).unwrap();
    assert_eq!(query, a(707, [&[1u8][..], &expected, &[0; 8]].concat()));
    assert!(purchase_counts(&[0; 3], &rows).is_err());
}
