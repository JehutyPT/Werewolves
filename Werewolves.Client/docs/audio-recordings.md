# Field recordings for the Mac game

The repository excludes the recordings. A clean checkout builds and runs silently. To enable offline audio, place your own files in `Werewolves.Client/Resources/Raw/Audio/` before building the app. Use `night.wav` for the night loop, `wolf-howl.mp3` for the pack call and `bear-growl.mp3` for the bear announcement. A missing effect has no play button.

Git ignores this folder, but local builds bundle its contents. Keep only the intended clips there and check their terms before sharing a build.

## Local rehearsal recordings

The two animal calls come from the [Yellowstone Sound Library](https://www.nps.gov/yell/learn/photosmultimedia/soundlibrary.htm). The National Park Service identifies the recordings as public domain.

* `wolf-howl.mp3` uses 3.32–7.44 seconds of [Wolf Howls Near Passing Car](https://www.nps.gov/yell/learn/photosmultimedia/sounds-wolves.htm), recorded by the National Park Service and MSU Acoustic Atlas/Jennifer Jerrett. The excerpt ends before the car passes. It was filtered, denoised, faded and levelled.
* `bear-growl.mp3` uses 42.36–47.22 seconds of [Grizzly Bear (vocalizations)](https://www.nps.gov/yell/learn/photosmultimedia/grizzlysounds.htm), recorded by the National Park Service/Dan Bergum. The excerpt was high-pass filtered, faded and levelled.

## Night loop

`night.wav` uses track 09, Night River Crickets Frogs, from the [AustralWaves Nature & Ambience Starter Pack](https://opengameart.org/content/cc0-nature-rain-water-ambiences-11-long-field-recordings-%C2%B7-52-min) curated by yorgen. The [pack](https://opengameart.org/sites/default/files/australwaves_cc0_ambience_pack.zip) is released under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/).

The 85-second loop uses seconds 5–95 of the field recording with a five-second equal-power crossfade, mono downmix at 24 kHz, +2 dB gain and 16-bit PCM encoding. There are no game cues mixed into the loop.
