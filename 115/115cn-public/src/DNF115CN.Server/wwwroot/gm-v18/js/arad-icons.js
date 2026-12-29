'use strict';

// Original vector symbols for interface actions; item art keeps its native assets.
const uiGlyphs = {
  delete: '<path d="M3 6h18M9 6V3h6v3M5 6l1 15h12l1-15M10 10v7m4-7v7"/>',
  unlock: '<rect class="ui-fill" x="4" y="10" width="16" height="11" rx="2"/><rect x="4" y="10" width="16" height="11" rx="2"/><path d="M8 10V6a4 4 0 0 1 7.7-1.5M12 14v3"/>',
  overview: '<path class="ui-fill" d="M5 3h14v12l-7 6-7-6Z"/><path d="M5 3h14v12l-7 6-7-6Z"/><circle cx="12" cy="9" r="2.5"/><path d="M8 16a4 4 0 0 1 8 0"/>',
  inventory: '<path class="ui-fill" d="M3 10h18v10H3Z"/><path d="M3 10V7a3 3 0 0 1 3-3h12a3 3 0 0 1 3 3v13H3V10Zm0 0h18M7 4v6m10-6v6"/><path class="ui-accent" d="M10 9h4v5h-4Z"/>',
  items: '<path class="ui-fill" d="M4 10h16v11H4Z"/><path d="M4 10v11h16V10M2.5 7h19v4h-19ZM12 7v14M12 7C6 7 5 5 6.5 3.5S11 3 12 7Zm0 0c6 0 7-2 5.5-3.5S13 3 12 7Z"/>',
  quests: '<path class="ui-fill" d="M5 3h14v18H5Z"/><path d="M17 7h4V5a2 2 0 0 0-4 0v14a2 2 0 0 1-2 2H3v-4h12M19 3H7a2 2 0 0 0-2 2v12M8 8h5m-5 4h4"/><path class="ui-accent" d="m10 8 1-2 1 2-1 2Z"/>',
  mail: '<path class="ui-fill" d="M3 6h18v13H3Z"/><rect x="3" y="6" width="18" height="13" rx="2"/><path d="m3 7 9 6 9-6M3 18l5-5m13 5-5-5"/><path class="ui-accent" d="m12 11 2 2-2 2-2-2Z"/>',
  wardrobe: '<path class="ui-fill" d="m8 3 4 2 4-2 5 4-3 4-2-1v11H8V10l-2 1-3-4Z"/><path d="m8 3 4 2 4-2 5 4-3 4-2-1v11H8V10l-2 1-3-4ZM8 3l4 7 4-7M12 10v11"/><path class="ui-accent" d="M10 14h4v3h-4Z"/>',
  dungeons: '<path class="ui-fill" d="m3 3 5 1 11 15-2 2L4 8Zm18 0-5 1L5 19l2 2L20 8Z"/><path d="m3 3 5 1 11 15-2 2L4 8Zm18 0-5 1-4 5m8-1-5 6M3 16l5 5m8-18 4 5M16 21l5-5M3 20l2 1m14-1 2 1"/>',
  weiyang: '<circle class="ui-fill" cx="12" cy="12" r="8"/><circle cx="12" cy="12" r="8"/><path d="M12 1v4m0 14v4M1 12h4m14 0h4M5 5l2 2m10 10 2 2M5 19l2-2M17 7l2-2"/><path class="ui-accent" d="m15.5 8.5-2 5-5 2 2-5Z"/>',
  activities: '<path class="ui-fill" d="M4 7h16v13H4Z"/><rect x="4" y="5" width="16" height="15" rx="2"/><path d="M8 3v4m8-4v4M4 10h16"/><path class="ui-accent" d="m12 12 1 2 2 .3-1.5 1.5.4 2.2-1.9-1-1.9 1 .4-2.2L9 14.3l2-.3Z"/>',
  cubes: '<path class="ui-fill" d="m12 2 8 6-2 11-6 3-6-3L4 8Z"/><path d="m12 2 8 6-2 11-6 3-6-3L4 8Zm0 0L8 9l4 13 4-13ZM4 8l4 1h8l4-1M6 19l6-3 6 3"/>',
  testing: '<path class="ui-fill" d="m13 3 7 7-4 4-7-7Z"/><path d="m13 3 7 7-4 4-7-7Zm0 0 2-2 7 7-2 2M11 9 3 17a2 2 0 0 0 4 4l8-8M2 6h4M4 4v4"/>',
  gold: '<ellipse class="ui-fill" cx="12" cy="6" rx="8" ry="3"/><ellipse cx="12" cy="6" rx="8" ry="3"/><path d="M4 6v12c0 4 16 4 16 0V6M4 10c0 4 16 4 16 0M4 14c0 4 16 4 16 0"/><path class="ui-accent" d="m12 4 2 2-2 2-2-2Z"/>',
  cash: '<path class="ui-fill" d="M3 5h18v4a3 3 0 0 0 0 6v4H3v-4a3 3 0 0 0 0-6Z"/><path d="M3 5h18v4a3 3 0 0 0 0 6v4H3v-4a3 3 0 0 0 0-6ZM8 8v8"/><path class="ui-accent" d="m14 8 3 4-3 4-3-4Z"/>',
  sp: '<path class="ui-fill" d="M3 5h7l2 2 2-2h7v15h-7l-2 2-2-2H3Z"/><path d="M3 5h7l2 2 2-2h7v15h-7l-2 2-2-2H3ZM12 7v15M6 9h3m-3 4h3m6 1h3"/><path class="ui-accent" d="m17 1 1 3 3 1-3 1-1 3-1-3-3-1 3-1Z"/>',
  custom: '<path class="ui-fill" d="m12 2 9 10-9 10-9-10Z"/><path d="m12 2 9 10-9 10-9-10ZM12 7v10m-5-5h10"/>',
  strength: '<path class="ui-fill" d="m4 11 5-3 6 2 3 8-6 3-7-4Z"/><path d="m4 11 5-3 6 2 3 8-6 3-7-4ZM9 8V4h3v6m0-6h3v6m0-4h3v8m0-5h3v8l-3 1"/>',
  intelligence: '<path class="ui-fill" d="M5 3h14v18H5Z"/><path d="M7 3h12v18H7a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Zm-2 15h14"/><path class="ui-accent" d="m12 6 2 4-2 4-2-4Z"/>',
  physical: '<path class="ui-fill" d="m15 3 6-1-1 6L8 20l-4-4Z"/><path d="m15 3 6-1-1 6L8 20l-4-4ZM3 13l8 8M5 19l-3 3M17 6l-7 7"/>',
  magical: '<path class="ui-fill" d="m12 2 3 7 7 3-7 3-3 7-3-7-7-3 7-3Z"/><path d="m12 2 3 7 7 3-7 3-3 7-3-7-7-3 7-3ZM4 4l2 2m12 12 2 2M20 4l-2 2M6 18l-2 2"/>',
  independent: '<circle class="ui-fill" cx="12" cy="12" r="7"/><circle cx="12" cy="12" r="7"/><path d="M12 2v5m0 10v5M2 12h5m10 0h5"/><path class="ui-accent" d="m12 9 3 3-3 3-3-3Z"/>',
  fame: '<path class="ui-fill" d="m3 6 5 4 4-6 4 6 5-4-2 12H5Z"/><path d="m3 6 5 4 4-6 4 6 5-4-2 12H5ZM6 21h12"/><path class="ui-accent" d="m12 11 2 2-2 2-2-2Z"/>',
  fatigue: '<path class="ui-fill" d="M12 21C-4 11 4 0 12 7c8-7 16 4 0 14Z"/><path d="M12 21C-4 11 4 0 12 7c8-7 16 4 0 14Z"/><path d="M7 12h3l2-3 1 6 2-3h2"/>'
};
const uiIcon = name => `<svg class="icon ui-icon" data-glyph="${name}" viewBox="0 0 24 24" aria-hidden="true" focusable="false">${uiGlyphs[name] || uiGlyphs.overview}</svg>`;
