/* Direct OpenRGB support, a working polling rate, SOCD groups and live colours through the 2.4 GHz receiver for the YUNZII RT75 PRO,
 * device 2865, firmware 0x0511.
 *
 * Adds a fourth USB interface (raw HID, usage FF60:61) that speaks the lighting part of the VialRGB protocol, which
 * OpenRGB 1.1 supports as "QMK (VialRGB Protocol)". The stock keyboard, media and YUNZII interfaces are unchanged.
 *
 * Polling rate: the stock firmware stores the setting (YUNZII command 03) but sends key reports at full speed whatever it
 * is. Here both places that send them go through send_reports(), which keeps the chosen distance between reports.
 *
 * The knob and macros can press and release within 1 ms, which a slower rate would merge into nothing. Their routines go
 * through turn_knob() and every_ms(), which wait while a report is waiting.
 *
 * SOCD groups: any number of groups of any number of keys, of which only one key at a time counts as pressed. The stock
 * firmware can only tie two keys to each other. key_event() takes the place of the stock routine that every key press and
 * release goes through, and leaves keys outside a group alone. The groups of all four profiles have a flash sector of their
 * own and are read and written with two commands that the stock firmware ignores, EA and 6A on YUNZII's interface.
 *
 * By 2.4 GHz the same setting counts: both places that hand reports to the radio go through send_by_radio().
 *
 * 2.4 GHz: commands that arrive by radio go through radio_command(). It knows EA and 6A too, and two more that the stock firmware
 * ignores: EB tells the battery level, also by cable, and 6B shows colours. Radio is slow, so the keyboard fades from one picture
 * to the next by itself. Neither keeps it awake. When no colours come any more, the user's own effect returns.
 *
 * Colours are never saved: save_settings() gives the stock code the user's own effect whenever it saves or reloads its settings.
 *
 * The build changes three pointers, ten branches and one other instruction in the stock code. Two pointers make the USB library use the tables
 * at the end of this file, which call the stock handlers for everything that is not interface 3, and one starts the
 * firmware through trial_start(). The branches are the calls of send_reports(), send_by_radio(), turn_knob(), every_ms(),
 * settings_command(), factory_reset(), radio_command() and save_settings(). The other instruction is the first one of the stock key routine.
 *
 * Trial: after flashing, the first start puts the bootloader's "stay in update mode" marker back and starts the
 * watchdog. Unless the flashing tool confirms that the keyboard works, the watchdog restarts it into update mode, where
 * the official firmware can be written again. Any other restart during the trial has the same effect.
 *
 * Live colours and the trial commands run in the USB interrupt, radio_command() in the radio's, everything else in the main loop.
 * Flash is written only
 * for the trial marker (sector 0x08004800) and the SOCD groups (sector 0x08027800). No other Vial/VIA commands (key maps, bootloader, ...) exist here.
 */
#include <stdint.h>
#include "leds.h"                       /* generated: LED table */

#define IFACE       3
#define EP_IN       0x84
#define REPORT      32

/* stock data */
#define CONFIG_MODE     (*(volatile uint8_t *)0x20007FD4)                       /* active lighting mode */
#define MODE_LEVEL      (*(volatile uint8_t *)(0x20007FEE + 0x20 + PICTURE))    /* brightness level of that mode, 0-4 */
#define LED_STATE       ((volatile uint8_t *)0x20009084)
#define PICTURE_BUF     ((volatile uint8_t *)0x20008CB8)                        /* 128 slots x R,G,B */
#define PICTURE         13
#define RATE            (*(volatile uint8_t *)0x20007FCE)   /* polling rate setting: 8000 Hz divided by 2, this many times */
#define SLOWEST         6                                   /* 125 Hz */
#define PENDING         (*(volatile uint8_t *)0x20000018)   /* reports waiting to be sent, one bit each */
#define PENDING_EP1     0x20                                /* the boot keyboard; the other five use endpoint 2 */
#define PENDING_EP2     0x5D
#define PENDING_KEYS    0x6D                                /* all but key travel (0x10), which the PC can request endlessly */
#define BATTERY         (*(volatile uint8_t *)0x20000494)   /* percent, 0 = not known yet. The stock code leaves it alone in wired mode */
#define IDLE            (*(volatile uint32_t *)0x20000480)  /* s since the last key press; the keyboard falls asleep by it */
#define PORT_C          (*(volatile uint32_t *)0x40020810)
#define NO_POWER        0x2000u                             /* pin 13: nothing comes from the cable */
#define NOT_FULL        0x4000u                             /* pin 14: the battery is still charging */
#define SCAN_STEADY     (*(volatile uint32_t *)0x20005D4C == 1000)  /* the sensors have been read for a while */
#define BATTERY_SAMPLE  ((volatile uint16_t *)0x20004946)   /* eight, 21 places apart */
#define LINK            (*(volatile uint8_t *)0x20000472)   /* 0-2: Bluetooth */
#define WIRED           (LINK == 6)
#define BY_RECEIVER     (LINK == 5)
#define CONNECTED       (*(volatile uint8_t *)0x2000047A == 1)      /* by radio */
#define TICKS           (*(volatile uint8_t *)0x200004A7)   /* counts 125 us steps up to 255. The stock code uses it only in wired mode */
#define USB_STATE       (*(volatile uint8_t *)0x20007B70)
#define CONFIGURED      3                                   /* USB state: the PC is listening */
#define EP_FREE         ((volatile uint8_t *)0x20000022)    /* endpoints 1 and 2: the PC has collected the last report */
#define USB             ((usb_t *)0x20007868)
#define PROFILE         (*(volatile uint8_t *)0x20007FCC)   /* active profile, 0-3 */
#define PRESSED         ((volatile uint8_t *)0x20007DF4)    /* one byte per column, one bit per row: past its actuation point */
#define TRAVEL          ((volatile uint16_t *)(0x20001480 + 0xFC0))     /* per key, 200 = 1 mm */
#define PACKET          ((volatile uint8_t *)0x20008E38)    /* [0] = 1: a command has arrived, [2] on: its 64 bytes, then the reply */
#define UPDATING        (*(volatile uint8_t *)0x20007C49)   /* on the way to update mode */

/* stock functions (Artery USB device library) */
typedef struct { volatile uint32_t *regs; } usb_t;
typedef struct { uint8_t type, request; uint16_t value, index, length; } setup_t;
typedef struct { uint16_t length; const uint8_t *data; } desc_t;

#define STOCK(addr, ret, ...)   ((ret (*)(__VA_ARGS__))((addr) | 1))
#define stock_init      STOCK(0x0801491C, uint32_t, usb_t *)
#define stock_clear     STOCK(0x08014874, uint32_t, usb_t *)
#define stock_setup     STOCK(0x08014964, uint32_t, usb_t *, const setup_t *)
#define stock_ep0_rx    STOCK(0x08014884, uint32_t, usb_t *)
#define stock_in        STOCK(0x080148F4, uint32_t, usb_t *, uint8_t)
#define ep_open         STOCK(0x08019B10, void, usb_t *, uint8_t, uint8_t, uint32_t)
#define ep_close        STOCK(0x08019AEE, void, usb_t *, uint8_t)
#define ep_send         STOCK(0x08019C02, void, usb_t *, uint8_t, const void *, uint32_t)
#define ctrl_recv       STOCK(0x08019636, void, usb_t *, void *, uint32_t)
#define ctrl_send       STOCK(0x0801964E, void, usb_t *, const void *, uint32_t)
#define ctrl_stall      STOCK(0x08019672, void, usb_t *)
#define stock_send      STOCK(0x080132C4, void, void)   /* sends what is pending, if the endpoints are free */
#define stock_radio     STOCK(0x08017A7C, void, void)   /* hands one packet to the radio, if it is free: reports, answers, battery level ... */
#define stock_macro     STOCK(0x0800D584, void, void)   /* next step of a running macro, called every ms */
#define stock_settings  STOCK(0x08013490, void, void)   /* obeys a command on YUNZII's interface, if one has arrived */
#define stock_reset     STOCK(0x08012818, void, uint32_t)   /* factory reset of settings, key maps and macros */
#define stock_save      STOCK(0x080072B0, void, void)   /* saves and reloads settings when asked to, called every 10 ms */
#define stock_dark      STOCK(0x08008AC4, void, void)   /* all lights off, effects start over */
#define stock_knob      STOCK(0x0801A628, void, void)   /* next press or release from turning the knob, called every ms */

/* SOCD groups. A group is rule, number of keys, red, green, blue (for the app only), then the slots of its keys in the order of
 * their priority. slot = column * 6 + row. */
#define SLOTS           126
#define GROUP_HEAD      5
enum { LAST = 1, FIRST, NONE, ORDER, DEEPEST };         /* which of the held keys counts */
struct groups {                                         /* of one profile */
    uint32_t magic;
    uint8_t  on, unused;
    uint16_t length;        /* of the groups together */
    uint8_t  data[504];
};
#define SAVED           ((const volatile struct groups *)0x08027800)    /* four of them, exactly one flash sector */
#define SAVED_MAGIC     0x31444353u                     /* "SCD1" */
_Static_assert(sizeof(struct groups) == 512, "groups of one profile");

/* Our RAM: above the stock stack top (0x2000E078), which nothing in the stock firmware uses. Not cleared at start-up. */
struct state {
    uint8_t  rx[REPORT];
    uint8_t  tx[REPORT];
    uint32_t active;        /* ACTIVE + effect once OpenRGB or our app has chosen one; cleared by trial_start() */
    uint8_t  busy;          /* a reply is still waiting to be collected */
    uint8_t  receiving;     /* the control transfer in progress is ours */
    uint16_t sent;          /* USB time of the last key report. Any start value will do: it costs one interval at most */
    /* cleared by trial_start() */
    uint32_t presses;       /* counts them */
    uint32_t when[SLOTS];   /* number of the last press of each key */
    uint8_t  keys[SLOTS];   /* HELD, HIDDEN */
    uint8_t  mode, level, light;    /* the user's own lighting, while PICTURE takes its place */
    uint8_t  swapped;       /* the stock code is saving: for the moment it sees the user's own lighting */
    uint8_t  storing;       /* the stock code is saving the user's own lighting, so this is no moment to take over */
    uint8_t  fading;        /* colours come with 6B */
    uint8_t  steps;         /* for a fade, of 3 ms each */
    uint8_t  third;         /* of the lights, whose turn it is */
    uint8_t  due;           /* reports that may go out by radio now, as in PENDING */
    uint8_t  saving;        /* profiles to save the draft for; asked by radio, done in the main loop */
    uint16_t sum;           /* of that draft */
    uint16_t quiet;         /* ms since the last colours */
    uint32_t idle;          /* IDLE as of the last ms */
    uint32_t volts;         /* battery in wired mode, as the sensor measures it; 0 = not measured */
    uint16_t pause;         /* ms until the next measurement */
    uint8_t  left[NUM_LEDS];        /* steps until the goal is reached */
    uint8_t  goal[NUM_LEDS * 3];    /* R,G,B per light */
    /* */
    struct groups draft;    /* groups on their way from the PC */
    uint32_t image[512];    /* the new contents of the flash sector */
};
#define HELD            1
#define HIDDEN          2   /* held, but the rest of the firmware does not know */
#define S               ((volatile struct state *)0x2000E100)
#define ACTIVE          0x4C533100u
#define EFFECT_OFF      0
#define EFFECT_DIRECT   1
#define GIVE_UP         3000                            /* ms without colours by radio before the user's own effect returns */

/* trial marker, in the sector the bootloader and the stock "enter update mode" command use */
#define MARK            (*(volatile uint32_t *)0x08004800)  /* UPDATE_MODE: the bootloader does not start the firmware */
#define CONFIRMED       (*(volatile uint32_t *)0x08004804)
#define UPDATE_MODE     0x55AA55AAu
#define CONFIRM_WORD    0x4B4F3537u
#define ERASED          0xFFFFFFFFu

#define FLASH_UNLOCK    (*(volatile uint32_t *)0x40023C04)
#define FLASH_STS       (*(volatile uint32_t *)0x40023C0C)
#define FLASH_CTRL      (*(volatile uint32_t *)0x40023C10)
#define FLASH_ADDR      (*(volatile uint32_t *)0x40023C14)
#define CTRL_PROGRAM    0x01u
#define CTRL_SECTOR     0x02u
#define CTRL_START      0x40u
#define CTRL_LOCKED     0x80u

#define WDT_CMD         (*(volatile uint32_t *)0x40003000)
#define WDT_DIV         (*(volatile uint32_t *)0x40003004)
#define WDT_RLD         (*(volatile uint32_t *)0x40003008)
#define WDT_STS         (*(volatile uint32_t *)0x4000300C)

/* Called by the main loop instead of the stock routine, for wired mode only. Leaves reports pending until the interval
 * since the last one has passed. The first report after a pause goes out at once. Reports hold the current state of the
 * keys, so what changes while one is waiting is sent together with it.
 * The time is the USB frame number: it counts 125 us steps at high speed, 1 ms steps at full speed, and wraps at 14 bits. */
__attribute__((used)) void send_reports(void)
{
    uint32_t rate = RATE;

    if (rate >= 1 && rate <= SLOWEST) {
        uint32_t pending = PENDING, status, now, interval = 1u << rate;

        if (!((pending & PENDING_EP1 && EP_FREE[0]) || (pending & PENDING_EP2 && EP_FREE[1])))
            return;                                     /* the stock routine would not send anything either */
        status = USB->regs[0x808 / 4];
        now = status >> 8 & 0x3FFF;
        if (status & 6)                                 /* not high speed */
            interval >>= 3;
        if (((now - S->sent) & 0x3FFF) < interval)
            return;
        S->sent = now;
    }
    stock_send();
}

/* The same with the 2.4 GHz receiver. The stock routine also sends other things than reports, which must not wait. So it is
 * called every time, and does not get to see reports that are not due yet. Those that wait together go out together, one per
 * call. By itself the stock routine leaves two steps of 125 us between packets, so 8000 Hz is no more than 4000 Hz here. */
__attribute__((used)) void send_by_radio(void)
{
    uint32_t rate = RATE, pending = PENDING, hidden;

    if (rate < 1 || rate > SLOWEST || !BY_RECEIVER) {
        S->due = 0;
        stock_radio();
        return;
    }
    if (!(S->due & pending))
        S->due = TICKS >= 1u << rate ? pending : 0;
    hidden = pending & ~S->due;
    __asm volatile("cpsid i");                          /* an interrupt may add reports */
    PENDING &= ~hidden;
    __asm volatile("cpsie i");
    stock_radio();
    if (S->due & ~PENDING) {                            /* one has been sent */
        S->due &= PENDING;
        TICKS = 0;
    }
    __asm volatile("cpsid i");
    PENDING |= hidden;
    __asm volatile("cpsie i");
}

/* With a limited rate: is a report still waiting that the next knob or macro step could overwrite? */
static int must_wait(void)
{
    uint32_t rate = RATE;

    return rate >= 1 && rate <= SLOWEST && PENDING & PENDING_KEYS && (WIRED ? USB_STATE == CONFIGURED : BY_RECEIVER && CONNECTED);
}

__attribute__((used)) void turn_knob(void)
{
    if (!must_wait())
        stock_knob();
}

/* ---- SOCD groups ---- */

/* The stock key routine. Its first instruction now leads to key_event(), so do that one here and continue after it. */
__attribute__((naked)) static void stock_key(uint32_t col, uint32_t row, uint32_t layer, uint32_t pressed)
{
    __asm__("push.w {r4-r10, lr}\n"
            "movw r12, #0x2001\n"
            "movt r12, #0x0801\n"
            "bx r12");
}

static const volatile struct groups *active_groups(void)
{
    const volatile struct groups *g = &SAVED[PROFILE & 3];

    return g->magic == SAVED_MAGIC && g->on && g->length <= sizeof g->data ? g : 0;
}

static int is_held(uint32_t slot)
{
    return S->keys[slot] & HELD && PRESSED[slot / 6] >> slot % 6 & 1;
}

/* Which key of a group counts as pressed now: a slot, or SLOTS for none. */
static uint32_t winner(const volatile uint8_t *group)
{
    uint32_t rule = group[0], best = SLOTS, held = 0, deepest = 0, i, slot;

    for (i = 0; i < group[1]; i++)
        if (is_held(slot = group[GROUP_HEAD + i]) && TRAVEL[slot] > deepest)
            deepest = TRAVEL[slot];
    for (i = 0; i < group[1]; i++) {
        slot = group[GROUP_HEAD + i];
        if (!is_held(slot))
            continue;
        held++;
        /* Keys within 0.1 mm of the deepest one are equally deep, and the last pressed of those counts. The key that counts
         * already may be 0.15 mm higher, so that two keys at the same depth do not take turns. */
        if (rule == DEEPEST && TRAVEL[slot] + (S->keys[slot] & HIDDEN ? 20 : 30) < deepest)
            continue;
        if (best == SLOTS || (rule == FIRST && S->when[slot] < S->when[best]) ||
            ((rule == LAST || rule == DEEPEST) && S->when[slot] > S->when[best]))
            best = slot;
    }
    return rule == NONE && held > 1 ? SLOTS : best;
}

/* Let only the winner of a group be pressed. Releases come first; the PC gets both in the same report. */
static void settle(const volatile uint8_t *group)
{
    uint32_t best = winner(group);

    for (uint32_t i = 0; i < group[1]; i++) {
        uint32_t slot = group[GROUP_HEAD + i];
        if (slot != best && S->keys[slot] == HELD) {
            S->keys[slot] = HELD | HIDDEN;
            stock_key(slot / 6, slot % 6, 0, 0);
        }
    }
    if (best < SLOTS && S->keys[best] & HIDDEN) {
        S->keys[best] = HELD;
        stock_key(best / 6, best % 6, 0, 1);
    }
}

/* In place of the stock key routine. The stock code updates PRESSED first. Layers above 0 are the extra actions of keys with
 * several, which groups leave alone. A hidden key stays hidden until it is released, also when its group disappears meanwhile. */
__attribute__((used)) void key_event(uint32_t col, uint32_t row, uint32_t layer, uint32_t pressed)
{
    uint32_t slot = col * 6 + row, hidden;
    const volatile struct groups *g;

    S->idle = 0;                                        /* so that radio_command() does not undo what the stock code does next */

    if (layer || slot >= SLOTS) {
        stock_key(col, row, layer, pressed);
        return;
    }
    g = active_groups();
    hidden = S->keys[slot] & HIDDEN;
    if (pressed) {
        S->keys[slot] = HELD | HIDDEN;
        S->when[slot] = ++S->presses;
    } else {
        S->keys[slot] = 0;
        if (!hidden)
            stock_key(col, row, 0, 0);
    }
    for (uint32_t at = 0; g && at < g->length; at += GROUP_HEAD + g->data[at + 1])
        for (uint32_t i = 0; i < g->data[at + 1]; i++)
            if (g->data[at + GROUP_HEAD + i] == slot) {
                settle(&g->data[at]);
                return;
            }
    if (pressed) {                                      /* in no group */
        S->keys[slot] = HELD;
        stock_key(col, row, 0, 1);
    }
}

static int draft_is_good(uint32_t sum);
static int save_draft(uint32_t profiles);
static void fade(void);
static void give_back(void);
static uint32_t current_effect(void);

/* The stock code only does this without a cable. Same samples, same scale: 1501 is 100 %, 1245 is 20 %, 1136 is empty. */
static void measure_battery(void)
{
    uint32_t sum = 0;

    if (!WIRED || !SCAN_STEADY)
        return;
    for (uint32_t i = 0; i < 8; i++)
        sum += BATTERY_SAMPLE[i * 21];
    sum >>= 3;
    S->volts = S->volts ? (S->volts * 3 + sum) >> 2 : sum;
}

static uint32_t battery(void)
{
    uint32_t v = S->volts, percent;

    if (!WIRED)
        return BATTERY;
    if (v < 0x470)                                      /* there is no telling: no battery, or not measured yet */
        return 0;
    percent = v >= 0x5D2 ? 100 : v >= 0x4DD ? 20 + (v - 0x4DD) * 80 / 245 : 20 - (0x4DD - v) * 20 / 110;
    return percent > 99 && PORT_C & NOT_FULL && !(PORT_C & NO_POWER) ? 99 : percent;
}

/* Every ms: the deepest key can change without any key being pressed or released. Then the next step of a running macro. */
__attribute__((used)) void every_ms(void)
{
    if (S->saving) {
        if (draft_is_good(S->sum))
            save_draft(S->saving);
        S->saving = 0;
    }
    S->idle = IDLE;
    if (++S->pause >= 1024) {
        S->pause = 0;
        measure_battery();
    }
    if (current_effect() != EFFECT_DIRECT)
        S->quiet = 0;
    else if (S->quiet >= GIVE_UP)
        give_back();
    else
        S->quiet = WIRED ? 0 : S->quiet + 1;
    if (S->fading)
        fade();

    const volatile struct groups *g = active_groups();

    for (uint32_t at = 0; g && at < g->length; at += GROUP_HEAD + g->data[at + 1])
        if (g->data[at] == DEEPEST)
            settle(&g->data[at]);
    if (!must_wait())
        stock_macro();
}

static void flash_open(void);
static void flash_wait(void);
static void flash_word(volatile uint32_t *where, uint32_t value);
static void flash_erase(uint32_t sector);

/* Whether the draft makes sense: complete groups, known rules, existing keys, no key twice. */
static int draft_is_good(uint32_t sum)
{
    volatile struct groups *d = &S->draft;
    uint32_t used[4] = { 0, 0, 0, 0 }, at, i;

    for (i = 0; i < sizeof *d; i++)
        sum -= ((volatile uint8_t *)d)[i];
    if (sum & 0xFFFF || d->magic != SAVED_MAGIC || d->on > 1 || d->length > sizeof d->data)
        return 0;
    for (at = 0; at < d->length; at += GROUP_HEAD + d->data[at + 1]) {
        if (at + GROUP_HEAD > d->length || at + GROUP_HEAD + d->data[at + 1] > d->length)
            return 0;
        if (d->data[at] < LAST || d->data[at] > DEEPEST || !d->data[at + 1])
            return 0;
        for (i = 0; i < d->data[at + 1]; i++) {
            uint32_t slot = d->data[at + GROUP_HEAD + i];
            if (slot >= SLOTS || used[slot >> 5] >> (slot & 31) & 1)
                return 0;
            used[slot >> 5] |= 1u << (slot & 31);
        }
    }
    return 1;
}

/* Save the draft as the groups of the chosen profiles (one bit each). */
static int save_draft(uint32_t profiles)
{
    volatile uint32_t *flash = (volatile uint32_t *)SAVED;
    const volatile uint32_t *draft = (const volatile uint32_t *)&S->draft;
    uint32_t i, differs = 0;

    for (i = 0; i < 512; i++) {
        S->image[i] = profiles >> (i >> 7) & 1 ? draft[i & 127] : flash[i];
        differs |= S->image[i] ^ flash[i];
    }
    if (!differs)
        return 1;
    flash_open();
    flash_erase((uint32_t)SAVED);
    for (i = 0; i < 512; i++)
        if (i & 127 && S->image[i] != ERASED)
            flash_word(&flash[i], S->image[i]);
    for (i = 0; i < 512; i += 128)                      /* what makes the groups count comes last */
        if (S->image[i] != ERASED)
            flash_word(&flash[i], S->image[i]);
    FLASH_CTRL |= CTRL_LOCKED;
    for (i = 0; i < 512; i++)
        if (flash[i] != S->image[i])
            return 0;
    return 1;
}

/* EA profile 0 page:            the reply has A5 in byte 2, the active profile in byte 4 and 56 bytes of the groups from byte 8.
 * 6A page:                      56 bytes of the draft from byte 8; page 0 starts a new draft. Reply: A5 in byte 2.
 * 6A FF 0 profiles sum-low sum-high:   save the draft for these profiles (one bit each). Reply: A5 in byte 2, or EE if refused.
 * By radio, 6A gets no reply, and saving waits for the main loop: read the groups to see whether it worked. */
static void group_command(volatile uint8_t *p, int radio)
{
    const volatile uint8_t *from = (const volatile uint8_t *)&SAVED[p[1] & 3];
    volatile uint8_t *draft = (volatile uint8_t *)&S->draft;
    uint32_t i, at;

    if (p[2])
        return;
    p[2] = 0xEE;
    if (p[0] == 0xEA) {
        if (p[1] > 3 || p[3] > 9)
            return;
        at = p[3] * 56;
        for (i = 0; i < 56; i++)
            p[8 + i] = SAVED[p[1]].magic == SAVED_MAGIC && at + i < sizeof S->draft ? from[at + i] : 0;
        p[4] = PROFILE;
    } else if (S->saving) {                             /* the draft is in use */
        return;
    } else if (p[1] == 0xFF && radio) {
        S->sum = p[4] | p[5] << 8;
        S->saving = p[3] & 15;
    } else if (p[1] == 0xFF) {
        if (!(p[3] & 15) || !draft_is_good(p[4] | p[5] << 8) || !save_draft(p[3] & 15))
            return;
    } else {
        if (p[1] > 9)
            return;
        at = p[1] * 56;
        for (i = at; i < sizeof S->draft && (!at || i < at + 56); i++)
            draft[i] = i < at + 56 ? p[8 + i - at] : 0;
    }
    p[2] = 0xA5;
}

/* EB: the reply has A5 in byte 2, then the battery in percent (0: not known), 1 = power from the cable + 2 = charging + 4 = wired mode
 * + 8 = the polling rate also limits reports by 2.4 GHz, and 1 if our app's colours are shown. Byte 1 is the version of these two commands. The rest stays as it was asked. */
static void status_command(volatile uint8_t *p)
{
    uint32_t pins = PORT_C;

    if (p[2])
        return;
    p[1] = 1;
    p[2] = 0xA5;
    p[3] = battery();
    p[4] = (pins & NO_POWER ? 0 : pins & NOT_FULL ? 3 : 1) | (WIRED ? 4 : 0) | 8;
    p[5] = S->fading && current_effect() == EFFECT_DIRECT;
}

static void take_over(uint32_t effect);

/* What the numbers from 0 to most stand for: finer steps where it is dark, because that is where one sees them. */
static uint32_t shade(uint32_t n, uint32_t most)
{
    return (n * n * 255 + most * most - 1) / (most * most);
}

static void aim(uint32_t channel, uint32_t value)
{
    S->goal[channel] = value;
    S->left[channel / 3] = S->steps;
}

/* 6B FF 1 fade:    start showing colours; from one picture to the next takes 3 ms times fade
 * 6B FF 0:         stop, the user's own effect returns
 * 6B page:         28 lights from byte 8, two bytes each: 5 bits red, 6 green, 5 blue. Three pages.
 * 6B 10 + page:    40 2/3 lights in bytes 2-6 and from byte 8, 4 bits per channel, the low half of a byte first. Two pages.
 * Lights are numbered like in leds[]. Pages do nothing unless started, or once another effect was chosen on the keyboard. */
static void colour_command(const volatile uint8_t *p)
{
    uint32_t i, at, page = p[1] & 15;

    if (p[1] == 0xFF) {
        if (p[2] == 1) {
            if (current_effect() != EFFECT_DIRECT) {
                if (S->storing)                         /* the app has to ask again */
                    return;
                take_over(EFFECT_DIRECT);
            }
            S->steps = p[3] ? p[3] : 1;
            for (i = 0; !S->fading && i < NUM_LEDS * 3; i++)        /* until colours come, what is there stays */
                aim(i, PICTURE_BUF[leds[i / 3].slot * 3 + i % 3]);
            S->fading = 1;
            S->quiet = 0;
        } else if (p[2] == 0) {
            S->quiet = GIVE_UP;                         /* for the main loop */
        }
        return;
    }
    if (!S->fading || current_effect() != EFFECT_DIRECT)
        return;
    if (p[1] < 3) {
        for (i = 0; i < 28 && page * 28 + i < NUM_LEDS; i++) {
            uint32_t v = p[8 + 2 * i] | p[9 + 2 * i] << 8;
            at = (page * 28 + i) * 3;
            aim(at, shade(v >> 11, 31));
            aim(at + 1, shade(v >> 5 & 63, 63));
            aim(at + 2, shade(v & 31, 31));
        }
    } else if (p[1] == 0x10 || p[1] == 0x11) {
        for (i = 0; i < 122 && page * 122 + i < NUM_LEDS * 3; i++)
            aim(page * 122 + i, shade(p[i < 10 ? 2 + i / 2 : 3 + i / 2] >> (i & 1) * 4 & 15, 15));
    } else {
        return;
    }
    S->quiet = 0;
}

/* Every ms, a third of the lights goes one step towards its goal. Those already there are written again: after the keyboard slept, the
 * stock code fills the picture from flash. */
static void fade(void)
{
    uint32_t third = S->third = S->third < 2 ? S->third + 1 : 0;

    if (S->swapped || current_effect() != EFFECT_DIRECT)
        return;
    for (uint32_t i = third; i < NUM_LEDS; i += 3) {
        volatile uint8_t *now = &PICTURE_BUF[leds[i].slot * 3];
        int32_t left = S->left[i];

        for (uint32_t c = 0; c < 3; c++)
            now[c] += ((int32_t)S->goal[i * 3 + c] - now[c]) / (left > 1 ? left : 1);
        if (left)
            S->left[i] = left - 1;
    }
}

static int is_ours(uint32_t command)
{
    return command == 0xEA || command == 0x6A || command == 0xEB || command == 0x6B;
}

static void our_command(int radio)
{
    volatile uint8_t *p = PACKET + 2;
    uint32_t sum = 0;

    for (uint32_t i = 0; i < 8; i++)
        sum += p[i];
    if ((sum & 0xFF) == 0xFF) {
        if (p[0] == 0xEB)
            status_command(p);
        else if (p[0] == 0x6B)
            colour_command(p);
        else
            group_command(p, radio);
    }
    PACKET[0] = 0;
}

/* In place of the stock command handler, in wired mode */
__attribute__((used)) void settings_command(void)
{
    if (PACKET[0] && !UPDATING && is_ours(PACKET[2]))
        our_command(0);
    else
        stock_settings();
}

/* The same for what comes by radio. Runs in the interrupt. The stock code has just set IDLE to 0, as for every command. */
__attribute__((used)) void radio_command(void)
{
    if (!UPDATING && is_ours(PACKET[2])) {
        if (PACKET[2] == 0xEB || PACKET[2] == 0x6B)
            IDLE = S->idle;
        our_command(1);
    } else {
        stock_settings();
    }
}

/* In place of the stock routine that saves settings. Live colours are not a setting: it gets to see the user's own effect. If it
 * loads other settings, such as another profile's, their effect is the user's from then on. */
__attribute__((used)) void save_settings(void)
{
    static const uint8_t lights[] = { 0, 20, 40, 60, 75 };
    uint32_t level = MODE_LEVEL;

    S->storing = 1;
    if (current_effect() != EFFECT_DIRECT) {
        stock_save();
        S->storing = 0;
        return;
    }
    S->swapped = 1;
    CONFIG_MODE = S->mode;
    MODE_LEVEL = S->level;
    LED_STATE[0x20] = S->light;
    stock_save();
    S->mode = CONFIG_MODE;
    S->level = MODE_LEVEL;
    S->light = LED_STATE[0x20];
    LED_STATE[0x1C] = 0;
    MODE_LEVEL = level;                                 /* it can be dimmed with Fn */
    LED_STATE[0x20] = lights[level < 4 ? level : 4];
    CONFIG_MODE = PICTURE;
    S->swapped = 0;
    S->storing = 0;
}

__attribute__((used)) void factory_reset(uint32_t keep)
{
    stock_reset(keep);
    for (uint32_t i = 0; i < 4; i++)
        if (SAVED[i].magic != ERASED) {
            flash_open();
            flash_erase((uint32_t)SAVED);
            FLASH_CTRL |= CTRL_LOCKED;
        }
}

static const uint8_t report_desc[] __attribute__((aligned(4))) = {
    0x06, 0x60, 0xFF, 0x09, 0x61, 0xA1, 0x01,
    0x09, 0x62, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x95, REPORT, 0x75, 0x08, 0x81, 0x02,
    0x09, 0x63, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x95, REPORT, 0x75, 0x08, 0x91, 0x02,
    0xC0 };

#define HID_DESC    9, 0x21, 0x11, 0x01, 0, 1, 0x22, sizeof report_desc, 0
static const uint8_t hid_desc[] __attribute__((aligned(4))) = { HID_DESC };

#define STOCK_IFACE(n, sub, prot, len)                                                              \
    9, 4, n, 0, 1, 3, sub, prot, 0,   9, 0x21, 0x11, 0x01, 0, 1, 0x22, len, 0,   7, 5, 0x81 + n, 3, 0x40, 0, 1

static const uint8_t config_desc[] __attribute__((aligned(4))) = {
    9, 2, 109, 0, 4, 1, 0, 0xA0, 0xF8,              /* stock: 84 bytes, 3 interfaces */
    STOCK_IFACE(0, 1, 1, 0x3B),
    STOCK_IFACE(1, 1, 1, 0xAB),
    STOCK_IFACE(2, 0, 0, 0x14),
    9, 4, IFACE, 0, 1, 3, 0, 0, 0,   HID_DESC,   7, 5, EP_IN, 3, 0x40, 0, 1 };
_Static_assert(sizeof config_desc == 109, "configuration length");

static const desc_t config_info = { sizeof config_desc, config_desc };

static uint32_t get16(const volatile uint8_t *p) { return p[0] | p[1] << 8; }
static void put16(volatile uint8_t *p, uint32_t v) { p[0] = v; p[1] = v >> 8; }

static void set_slot(uint32_t slot, uint32_t h, uint32_t s, uint32_t v)
{
    uint32_t pos = h * 6, f = pos & 0xFF, r, g, b;
    uint32_t p = (v * (256 - s)) >> 8;
    uint32_t q = (v * (65536 - s * f)) >> 16;
    uint32_t t = (v * (65536 - s * (256 - f))) >> 16;

    if (s == 0)
        p = q = t = v;
    switch (pos >> 8) {
    case 0:  r = v; g = t; b = p; break;
    case 1:  r = q; g = v; b = p; break;
    case 2:  r = p; g = v; b = t; break;
    case 3:  r = p; g = q; b = v; break;
    case 4:  r = t; g = p; b = v; break;
    default: r = v; g = p; b = q; break;
    }
    PICTURE_BUF[slot * 3] = r;
    PICTURE_BUF[slot * 3 + 1] = g;
    PICTURE_BUF[slot * 3 + 2] = b;
}

static void flash_open(void)
{
    FLASH_UNLOCK = 0x45670123;
    FLASH_UNLOCK = 0xCDEF89AB;
}

static void flash_wait(void)
{
    for (uint32_t n = 20000000; n && FLASH_STS & 1; n--)
        ;
}

static void flash_word(volatile uint32_t *where, uint32_t value)
{
    FLASH_CTRL |= CTRL_PROGRAM;
    *where = value;
    flash_wait();
    FLASH_CTRL &= ~CTRL_PROGRAM;
}

static void flash_erase(uint32_t sector)
{
    FLASH_CTRL |= CTRL_SECTOR;
    FLASH_ADDR = sector;
    FLASH_CTRL |= CTRL_START;
    flash_wait();
    FLASH_CTRL &= ~CTRL_SECTOR;
}

/* Set the watchdog to (ticks + 1) x 6.4 ms, restarting its count. 0xFFF is about 26 s, the maximum. */
static void watchdog(uint32_t ticks)
{
    WDT_CMD = 0x5555;
    WDT_DIV = 6;
    WDT_RLD = ticks;
    WDT_CMD = 0xAAAA;
    WDT_CMD = 0xCCCC;
    for (uint32_t n = 4000000; n && WDT_STS & 3; n--)
        ;
    WDT_CMD = 0xAAAA;
}

/* First code to run after the bootloader. Uses no RAM except our own and the stack, which the bootloader has set up. */
__attribute__((used, noreturn)) void trial_start(void)
{
    S->active = 0;
    for (volatile uint8_t *p = (volatile uint8_t *)&S->presses; p < (volatile uint8_t *)&S->draft; p++)
        *p = 0;
    if (MARK == ERASED && CONFIRMED == ERASED) {        /* only right after flashing */
        flash_open();
        flash_word(&MARK, UPDATE_MODE);
        FLASH_CTRL |= CTRL_LOCKED;
        if (MARK == UPDATE_MODE)                        /* never restart in circles without the marker */
            watchdog(0xFFF);
    }
    ((void (*)(void))(0x080054F8 | 1))();               /* stock start-up */
    __builtin_unreachable();
}

/* 7E "TRY" op: 0 = status, 1 = give the trial another 26 s, 2 = keep this firmware.
 * Reply byte 5: 1 = on trial, 2 = confirmed, 3 = flash busy, ask again. */
static void trial_command(uint32_t op, volatile uint8_t *tx)
{
    if (MARK == UPDATE_MODE && op == 1)
        WDT_CMD = 0xAAAA;
    if (MARK == UPDATE_MODE && op == 2) {
        if (!(FLASH_CTRL & CTRL_LOCKED) || FLASH_STS & 1) {     /* the stock firmware is saving settings */
            tx[5] = 3;
            return;
        }
        flash_open();
        flash_erase((uint32_t)&MARK);
        if (MARK == ERASED)
            flash_word(&CONFIRMED, CONFIRM_WORD);
        FLASH_CTRL |= CTRL_LOCKED;
        watchdog(155);                                  /* it cannot be stopped, so restart cleanly in 1 s */
    }
    tx[5] = MARK == ERASED && CONFIRMED == CONFIRM_WORD ? 2 : 1;
}

/* Show the RAM picture buffer, starting black. RAM only: the saved lighting settings stay as they were. */
static void take_over(uint32_t effect)
{
    if (CONFIG_MODE != PICTURE || (S->active != ACTIVE + EFFECT_DIRECT && S->active != ACTIVE + EFFECT_OFF)) {
        S->mode = CONFIG_MODE;
        S->level = MODE_LEVEL;
        S->light = LED_STATE[0x20];
    }
    for (uint32_t i = 0; i < 384; i++)
        PICTURE_BUF[i] = 0;
    LED_STATE[1] = 0;               /* scan position */
    LED_STATE[2] = 0;
    LED_STATE[0x1C] = 0;            /* no reload from flash */
    MODE_LEVEL = 4;
    LED_STATE[0x20] = 75;           /* what level 4 stands for */
    CONFIG_MODE = PICTURE;
    S->active = ACTIVE + effect;
}

static uint32_t current_effect(void)
{
    return S->active == ACTIVE + EFFECT_DIRECT && (S->swapped || CONFIG_MODE == PICTURE) ? EFFECT_DIRECT : EFFECT_OFF;
}

/* Back to the user's own effect. In the main loop. */
static void give_back(void)
{
    stock_dark();
    __asm__ volatile("cpsid i" ::: "memory");           /* colours by cable may arrive at any time */
    if (current_effect() == EFFECT_DIRECT && S->quiet >= GIVE_UP) {
        S->active = 0;
        S->fading = 0;
        CONFIG_MODE = S->mode;
        MODE_LEVEL = S->level;
        LED_STATE[0x20] = S->light;
        LED_STATE[0x1C] = 1;                            /* a picture of the user's comes from flash */
    }
    __asm__ volatile("cpsie i" ::: "memory");
    S->quiet = 0;
}

/* tx starts as a copy of rx; change it into the reply */
static void command(const volatile uint8_t *rx, volatile uint8_t *tx)
{
    uint32_t i, n;

    switch (rx[0]) {
    case 0x01:                                          /* VIA protocol version, big endian */
        tx[1] = 0;
        tx[2] = 9;
        tx[3] = 0;
        return;
    case 0x04:                                          /* key code at [layer, row, col] */
        tx[4] = tx[5] = tx[6] = 0;
        for (i = 0; i < NUM_LEDS; i++)
            if (leds[i].row == rx[2] && leds[i].col == rx[3])
                tx[5] = leds[i].key;
        return;
    case 0x7E:
        if (rx[1] != 'T' || rx[2] != 'R' || rx[3] != 'Y' || rx[4] > 2)
            break;
        trial_command(rx[4], tx);
        return;
    case 0xFE:
        if (rx[1] != 0x00)
            break;
        for (i = 0; i < REPORT; i++)                    /* Vial version 6, 8-byte ID, VialRGB flag; ours: polling rate works */
            tx[i] = i == 0 ? 6 : i >= 4 && i < 12 ? "RT75LIVE"[i - 4] : i == 12 || i == 13;
        return;
    case 0x08:
        for (i = 2; i < REPORT; i++)
            tx[i] = 0;
        switch (rx[1]) {
        case 0x40:                                      /* VialRGB version, maximum brightness */
            tx[2] = 1;
            tx[4] = 255;
            return;
        case 0x41:                                      /* effect, speed, h, s, v */
            tx[2] = current_effect();
            tx[7] = 255;
            return;
        case 0x42:                                      /* effects above the given one ("off" is implied) */
            for (i = 2; i < REPORT; i++)
                tx[i] = 0xFF;
            if (get16(rx + 2) < EFFECT_DIRECT)
                put16(tx + 2, EFFECT_DIRECT);
            return;
        case 0x43:
            put16(tx + 2, NUM_LEDS);
            return;
        case 0x44:
            i = get16(rx + 2);
            if (i < NUM_LEDS) {
                tx[2] = leds[i].x;
                tx[3] = leds[i].y;
                tx[4] = 4;                              /* key light */
                tx[5] = leds[i].row;
                tx[6] = leds[i].col;
                tx[7] = 1;
            } else {
                tx[5] = tx[6] = 0xFF;
            }
            return;
        }
        break;
    case 0x07:
        if (rx[1] == 0x41) {
            i = get16(rx + 2);
            if (i > EFFECT_DIRECT)
                break;
            S->fading = 0;
            S->quiet = 0;
            if (i != EFFECT_DIRECT || current_effect() != EFFECT_DIRECT)
                take_over(i);
            return;
        }
        if (rx[1] == 0x42) {                            /* first LED, count, then H,S,V each */
            i = get16(rx + 2);
            n = rx[4];
            if (n > 9 || i + n > NUM_LEDS)
                break;
            S->fading = 0;
            for (rx += 5; n; n--, i++, rx += 3)
                set_slot(leds[i].slot, rx[0], rx[1], rx[2]);
            return;
        }
        break;
    }
    tx[0] = 0xFF;                                       /* VIA: not handled */
}

static uint32_t usb_init(usb_t *usb)
{
    uint32_t r = stock_init(usb);

    S->busy = 0;
    S->receiving = 0;
    ep_open(usb, EP_IN, 3, 0x40);
    return r;
}

static uint32_t usb_clear(usb_t *usb)
{
    S->busy = 0;
    ep_close(usb, EP_IN);
    return stock_clear(usb);
}

static uint32_t usb_setup(usb_t *usb, const setup_t *req)
{
    uint32_t kind = req->type & 0x60, n = req->length;

    S->receiving = 0;
    if ((req->type & 0x1F) != 1 || req->index != IFACE)
        return stock_setup(usb, req);

    if (kind == 0x00 && req->request == 6) {
        const uint8_t *d;
        uint32_t size;
        if (req->value >> 8 == 0x22) {
            d = report_desc;
            size = sizeof report_desc;
        } else if (req->value >> 8 == 0x21) {
            d = hid_desc;
            size = sizeof hid_desc;
        } else {
            ctrl_stall(usb);
            return 0;
        }
        ctrl_send(usb, d, n < size ? n : size);
        return 0;
    }
    if (kind == 0x20 && req->request == 9) {            /* SET_REPORT: a command from OpenRGB */
        if (n == REPORT) {
            S->receiving = 1;
            ctrl_recv(usb, (void *)S->rx, REPORT);
        } else {
            ctrl_stall(usb);
        }
        return 0;
    }
    if (kind == 0x20 && req->request == 1) {            /* GET_REPORT */
        ctrl_send(usb, (const void *)S->tx, n < REPORT ? n : REPORT);
        return 0;
    }
    return stock_setup(usb, req);                       /* idle, protocol, alternate setting */
}

static uint32_t usb_ep0_rx(usb_t *usb)
{
    volatile uint32_t *enabled = usb->regs + 0x980 / 4; /* endpoint 4 IN control: bit 31 = still sending */
    volatile uint8_t *tx = S->tx;
    uint8_t unused[REPORT];

    if (!S->receiving)
        return stock_ep0_rx(usb);
    S->receiving = 0;

    if (S->busy && *enabled >> 31) {                    /* last reply not collected: obey, but do not answer */
        usb->regs[0x834 / 4] |= 1 << (EP_IN & 15);      /* and make sure its data really is on the way */
        tx = unused;
    }
    for (uint32_t i = 0; i < REPORT; i++)
        tx[i] = S->rx[i];
    command(S->rx, tx);
    if (tx == S->tx) {
        S->busy = 1;
        ep_send(usb, EP_IN, (const void *)tx, REPORT);
    }
    return 0;
}

static uint32_t usb_in(usb_t *usb, uint8_t ep)
{
    if ((ep & 0x7F) == (EP_IN & 0x7F)) {
        S->busy = 0;
        return 0;
    }
    return stock_in(usb, ep);
}

static const desc_t *usb_config(void) { return &config_info; }

/* Replacements for the stock tables at 0x20000164 and 0x2000018C. The build script fills in the stock entries from
 * the official image and checks the ones replaced here. */
__attribute__((used, section(".tables"))) const void *const class_table[10] = {
    usb_init, usb_clear, usb_setup, 0, usb_ep0_rx, usb_in, 0, 0, 0, 0 };
__attribute__((used, section(".tables"))) const void *const desc_table[11] = {
    0, 0, usb_config, 0, 0, 0, 0, 0, 0, 0, usb_config };    /* full speed and high speed */
