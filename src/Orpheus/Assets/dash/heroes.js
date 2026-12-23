// How the dashboard starts out, for each way of showing the Swarm: "style:side" for a laptop (m), an ultrawide (x) and a small
// window (s). Each panel is [column, row, width, height]. beside / under: where the "Needs you" card goes; classic: one panel
// with the Swarm and a summary. Settings reads this file too (DashPanels.Plans), so the part after "=" has to stay plain JSON.
'use strict';
const PLANS = {
  "m": {
    "beside:right": {"focus": [0, 0, 6, 4], "hero": [6, 0, 6, 9], "night": [0, 4, 6, 5], "ahead": [0, 9, 4, 8], "market": [4, 9, 4, 4], "weather": [8, 9, 4, 4], "fx": [4, 13, 4, 4], "todo": [8, 13, 4, 4]},
    "beside:left": {"focus": [6, 0, 6, 4], "hero": [0, 0, 6, 9], "night": [6, 4, 6, 5], "ahead": [8, 9, 4, 8], "market": [4, 9, 4, 4], "weather": [0, 9, 4, 4], "fx": [4, 13, 4, 4], "todo": [0, 13, 4, 4]},
    "beside:centre": {"focus": [0, 0, 3, 4], "hero": [3, 0, 6, 9], "ahead": [9, 0, 3, 9], "night": [0, 4, 3, 5], "market": [0, 9, 4, 8], "weather": [4, 9, 4, 4], "fx": [4, 13, 4, 4], "todo": [8, 9, 4, 8]},
    "under:right": {"night": [0, 0, 6, 5], "ahead": [0, 5, 6, 4], "market": [0, 9, 6, 4], "weather": [0, 13, 3, 4], "fx": [3, 13, 3, 4], "hero": [6, 0, 6, 9], "focus": [6, 9, 6, 4], "todo": [6, 13, 6, 4]},
    "under:left": {"night": [6, 0, 6, 5], "ahead": [6, 5, 6, 4], "market": [6, 9, 6, 4], "weather": [9, 13, 3, 4], "fx": [6, 13, 3, 4], "hero": [0, 0, 6, 9], "focus": [0, 9, 6, 4], "todo": [0, 13, 6, 4]},
    "under:centre": {"hero": [3, 0, 6, 11], "focus": [3, 11, 6, 6], "night": [0, 0, 3, 6], "weather": [0, 6, 3, 6], "fx": [0, 12, 3, 5], "ahead": [9, 0, 3, 7], "market": [9, 7, 3, 5], "todo": [9, 12, 3, 5]},
    "classic:left": {"hero": [0, 0, 8, 9], "night": [8, 0, 4, 5], "weather": [8, 5, 4, 4], "ahead": [0, 9, 4, 8], "market": [4, 9, 4, 4], "fx": [4, 13, 4, 4], "todo": [8, 9, 4, 4], "money": [8, 13, 4, 4]},
    "classic:right": {"hero": [4, 0, 8, 9], "night": [0, 0, 4, 5], "weather": [0, 5, 4, 4], "ahead": [8, 9, 4, 8], "market": [4, 9, 4, 4], "fx": [4, 13, 4, 4], "todo": [0, 9, 4, 4], "money": [0, 13, 4, 4]},
    "classic:centre": {"hero": [0, 0, 12, 8], "night": [0, 8, 4, 5], "market": [4, 8, 4, 5], "weather": [8, 8, 4, 5], "ahead": [0, 13, 4, 4], "fx": [4, 13, 4, 4], "todo": [8, 13, 4, 4]}
  },
  "x": {
    "under:centre": {"market": [0, 0, 8, 6], "weather": [0, 6, 4, 6], "fx": [4, 6, 4, 6], "money": [0, 12, 4, 6], "fares": [4, 12, 4, 6], "hero": [8, 0, 8, 12], "focus": [8, 12, 8, 6], "ahead": [16, 0, 8, 6], "night": [16, 6, 4, 6], "todo": [20, 6, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]},
    "under:left": {"hero": [0, 0, 8, 12], "focus": [0, 12, 8, 6], "market": [8, 0, 8, 6], "weather": [8, 6, 4, 6], "fx": [12, 6, 4, 6], "money": [8, 12, 4, 6], "fares": [12, 12, 4, 6], "ahead": [16, 0, 8, 6], "night": [16, 6, 4, 6], "todo": [20, 6, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]},
    "under:right": {"market": [0, 0, 8, 6], "weather": [0, 6, 4, 6], "fx": [4, 6, 4, 6], "money": [0, 12, 4, 6], "fares": [4, 12, 4, 6], "ahead": [8, 0, 8, 6], "night": [8, 6, 4, 6], "todo": [12, 6, 4, 6], "pc": [8, 12, 4, 6], "habits": [12, 12, 4, 6], "hero": [16, 0, 8, 12], "focus": [16, 12, 8, 6]},
    "beside:right": {"market": [0, 0, 8, 6], "weather": [0, 6, 4, 6], "fx": [4, 6, 4, 6], "focus": [8, 0, 8, 6], "ahead": [8, 6, 8, 6], "hero": [16, 0, 8, 12], "money": [0, 12, 4, 6], "fares": [4, 12, 4, 6], "night": [8, 12, 4, 6], "todo": [12, 12, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]},
    "beside:left": {"hero": [0, 0, 8, 12], "focus": [8, 0, 8, 6], "ahead": [8, 6, 8, 6], "market": [16, 0, 8, 6], "weather": [16, 6, 4, 6], "fx": [20, 6, 4, 6], "money": [0, 12, 4, 6], "fares": [4, 12, 4, 6], "night": [8, 12, 4, 6], "todo": [12, 12, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]},
    "beside:centre": {"focus": [0, 0, 8, 6], "market": [0, 6, 8, 6], "hero": [8, 0, 8, 12], "ahead": [16, 0, 8, 6], "weather": [16, 6, 4, 6], "fx": [20, 6, 4, 6], "money": [0, 12, 4, 6], "fares": [4, 12, 4, 6], "night": [8, 12, 4, 6], "todo": [12, 12, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]},
    "classic:centre": {"market": [0, 0, 6, 6], "fx": [0, 6, 6, 6], "hero": [6, 0, 12, 12], "ahead": [18, 0, 6, 6], "night": [18, 6, 6, 6], "weather": [0, 12, 4, 6], "money": [4, 12, 4, 6], "fares": [8, 12, 4, 6], "todo": [12, 12, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]},
    "classic:left": {"hero": [0, 0, 12, 12], "market": [12, 0, 6, 6], "fx": [12, 6, 6, 6], "ahead": [18, 0, 6, 6], "night": [18, 6, 6, 6], "weather": [0, 12, 4, 6], "money": [4, 12, 4, 6], "fares": [8, 12, 4, 6], "todo": [12, 12, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]},
    "classic:right": {"market": [0, 0, 6, 6], "fx": [0, 6, 6, 6], "ahead": [6, 0, 6, 6], "night": [6, 6, 6, 6], "hero": [12, 0, 12, 12], "weather": [0, 12, 4, 6], "money": [4, 12, 4, 6], "fares": [8, 12, 4, 6], "todo": [12, 12, 4, 6], "pc": [16, 12, 4, 6], "habits": [20, 12, 4, 6]}
  },
  "s": {
    "beside:right": {"focus": [0, 0, 6, 5], "hero": [6, 0, 6, 11], "night": [0, 5, 6, 6]},
    "beside:left": {"focus": [6, 0, 6, 5], "hero": [0, 0, 6, 11], "night": [6, 5, 6, 6]},
    "beside:centre": {"hero": [0, 0, 12, 9], "focus": [0, 9, 12, 4], "night": [0, 13, 6, 6], "ahead": [6, 13, 6, 6]},
    "under:centre": {"hero": [0, 0, 12, 9], "focus": [0, 9, 12, 4], "night": [0, 13, 6, 6], "ahead": [6, 13, 6, 6]},
    "under:right": {"night": [0, 0, 6, 7], "ahead": [0, 7, 6, 7], "hero": [6, 0, 6, 9], "focus": [6, 9, 6, 5]},
    "under:left": {"night": [6, 0, 6, 7], "ahead": [6, 7, 6, 7], "hero": [0, 0, 6, 9], "focus": [0, 9, 6, 5]},
    "classic:left": {"hero": [0, 0, 12, 9], "night": [0, 9, 6, 6], "ahead": [6, 9, 6, 6]},
    "classic:centre": {"hero": [0, 0, 12, 9], "night": [0, 9, 6, 6], "ahead": [6, 9, 6, 6]},
    "classic:right": {"hero": [0, 0, 12, 9], "night": [0, 9, 6, 6], "ahead": [6, 9, 6, 6]}
  }
};
