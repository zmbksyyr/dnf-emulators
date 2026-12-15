use super::*;

#[test]
fn auth_rejects_foreign_identity_and_preserves_binding_on_reselection() {
    let app = app();
    let mut connection = crate::ClientSession::new(11, 33102);
    let login = |id: u16| {
        let name = id.to_string();
        let mut bytes = (name.len() as u32).to_le_bytes().to_vec();
        bytes.extend(name.as_bytes());
        bytes
    };
    let account = app.db.account_id();
    assert!(
        connection
            .dispatch(&app, 1, 1, &login(account.0 + 1), 1)
            .is_err()
    );
    assert_eq!(connection.account_id(), None);
    connection
        .dispatch(&app, 1, 2, &login(account.0), 2)
        .unwrap();
    assert_eq!(connection.account_id(), Some(account));
    connection.dispatch(&app, 4, 3, &[0, 0], 3).unwrap();
    connection.dispatch(&app, 7, 4, &[], 4).unwrap();
    assert_eq!(connection.account_id(), Some(account));
    assert!(connection.session.selected.is_none());
    connection.session.account = Some(crate::AccountId(account.0 + 1));
    assert!(connection.dispatch(&app, 8, 5, &[], 5).is_err());
    connection.session.account = Some(account);
    connection.dispatch(&app, 3, 6, &[], 6).unwrap();
    assert_eq!(connection.account_id(), None);
}
