use super::*;
#[test]
fn gm_learning_rollback_and_reopen() {
    let app = app();
    let (mut s, _) = login(&app, 11, 4);
    app.edit_role(crate::management::RoleEdit {
        id: 5,
        stage: 3,
        sp: 500,
        tp: 13,
    })
    .unwrap();
    let v = dispatch(&app, &mut s, 29, &[0, 1, 109, 0, 0, 1, 0, 0]);
    assert_eq!(v[0].body[0], 1);
    assert_eq!(wire::u16at(&v[0].body, 2).unwrap(), 485);
    assert_eq!(wire::u16at(&v[0].body, 8).unwrap(), 109);
    let before = serde_json::to_vec(&app.db.get(5).unwrap()).unwrap();
    assert!(
        app.dispatch(&mut s, 29, &[0, 1, 109, 0, 0, 255, 0, 0], 0)
            .is_err()
    );
    assert_eq!(before, serde_json::to_vec(&app.db.get(5).unwrap()).unwrap());
    let v = dispatch(&app, &mut s, 29, &[0, 1, 109, 0, 1, 1, 0, 0]);
    assert_eq!(wire::u16at(&v[0].body, 2).unwrap(), 500);
    app.edit_role(crate::management::RoleEdit {
        id: 5,
        stage: 0,
        sp: 122,
        tp: 7,
    })
    .unwrap();
    let r = app.db.get(5).unwrap();
    assert_eq!(r.points(&app.resources.catalog).unwrap(), (122, 7));
    assert_eq!(r.stage, 0);
}
#[test]
fn hunter_learning_requests() {
    let mut frames = Vec::new();
    for ids in [&[6u16, 7, 78, 80, 83, 85, 90, 91][..], &[82]] {
        let mut body = vec![0, ids.len() as u8];
        for id in ids {
            body.extend(id.to_le_bytes());
            body.extend([0, 1]); // raise one rank
        }
        body.push(0);
        frames.extend(request_frame(29, ids.len() as u16, &body));
    }
    let mut history = Cursor::new(frames);
    for (count, spent) in [(8, 195), (1, 50)] {
        let a = app();
        let (mut s, _) = login(&a, 11, 3);
        let (op, _, request) = wire::read_request(&mut history).unwrap();
        let before = a.db.get(4).unwrap().points(&a.resources.catalog).unwrap().0;
        let result = dispatch(&a, &mut s, op, &request);
        let ack = &result[0].body;
        assert_eq!((ack[0], ack[6]), (1, count));
        assert_eq!(wire::u16at(ack, 2).unwrap(), before - spent);
        let target = if count == 1 {
            assert_eq!(wire::u16at(ack, 8).unwrap(), 82);
            let from = ack[7];
            let to = if from == 0 { 1 } else { 0 };
            let moved = dispatch(&a, &mut s, 28, &[0, from, to, 255, 255, 255, 255]);
            assert_eq!(moved, [wire::a(28, [1, 0, from, to])]);
            Some(to)
        } else {
            None
        };
        dispatch(&a, &mut s, 7, &[]);
        let (mut fresh, town) = login(&a, 11, 3);
        if let Some(to) = target {
            let role = a.db.get(4).unwrap();
            let skill = role.skills.iter().find(|row| row.id == 82).unwrap();
            assert_eq!((skill.level, skill.slot), (ack[10], u16::from(to)));
            assert!(town.contains(&wire::town::book(&role, &a.resources.catalog).unwrap()));
        }
        assert_eq!(
            a.db.get(4).unwrap().points(&a.resources.catalog).unwrap().0,
            before - spent
        );
        dispatch(&a, &mut fresh, 7, &[]);
    }
    assert_eq!(history.position(), history.get_ref().len() as u64);
}
