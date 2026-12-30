'use strict';

// Drive the actual Vben alert dialog, including focus, close and validation hooks.
async function answerConfirm(page, accept = true, text) {
    const box = page.locator('.gm-confirm[role="alertdialog"]');
    await box.waitFor({state:'visible',timeout:5000});
    const message = await box.locator('.gm-confirm-message').textContent();
    if (text !== undefined) await box.locator('.gm-confirm-input').fill(text);
    await box.locator('[data-gm-confirm="'+(accept?'accept':'cancel')+'"]').click({timeout:5000});
    await box.waitFor({state:'hidden',timeout:5000});
    return message;
}

module.exports = {answerConfirm};
