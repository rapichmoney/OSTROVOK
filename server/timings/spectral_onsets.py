"""Learn bounded onset corrections from three passes and local spectral energy."""
import numpy as np


def envelope(pcm):
    # 25 ms windows, 10 ms hop at 16 kHz.
    frames = np.lib.stride_tricks.sliding_window_view(np.pad(pcm, 200), 400)[::160]
    power = abs(np.fft.rfft(frames * np.hanning(400), axis=1)) ** 2
    bands = np.log(1e-8 + np.add.reduceat(power, [2, 8, 20, 45, 90], axis=1))
    return (bands - bands.mean(0)) / np.maximum(.25, bands.std(0))


def features(env, center, models, duration, preceding):
    delta = np.asarray([t-center if t is not None else 0 for t in models])
    window = np.arange(-12, 13) + round(100*center)
    patch = env[window.clip(0, len(env)-1)].reshape(5, 5, -1).mean(1)
    return np.r_[1., np.clip(delta, -.3, .3)*5, np.tanh(delta*25),
                 np.minimum(abs(delta)*5, 1), np.array([t is None for t in models]),
                 min(duration, 1), min(preceding, 1), patch.ravel(), np.diff(patch,axis=0).ravel()]


def fit(x, y, penalty=80):
    # Outliers from a different verse must not dominate the fit.
    return np.linalg.solve(x.T @ x + penalty*np.eye(x.shape[1]), x.T @ y.clip(-.15,.15))


def correct(words, estimates):
    if len(words) != len(estimates):
        raise ValueError("one prediction per word required")
    result = [dict(w) for w in words]
    for i, (word, delta) in enumerate(zip(result, estimates)):
        if not i or word.get("estimated") or not np.isfinite(delta):
            continue
        start = round(word["seconds"] + float(np.clip(delta, -.08, .08)), 3)
        previous = result[i-1]
        lower = previous["endSeconds"] if previous.get("estimated") else previous["seconds"]+.02
        if lower <= start <= word["endSeconds"]-.02 and word["endSeconds"]-start <= 4:
            previous["endSeconds"] = min(previous["endSeconds"], start)
            word["seconds"] = start
    return result

def train_excluding(rows, recording):
    """Fit on other recordings, using prefiltered training rows."""
    samples = [(vector, error) for key, vector, error in rows if key != recording]
    if not samples:
        raise ValueError("no independent training data")
    x, y = zip(*samples)
    return fit(np.asarray(x), np.asarray(y))


def score_inside(rows):
    """Keep misses in the denominator even when the first token is absent."""
    from evaluate_alignment import score

    references, predictions = [], []
    for expected, actual in rows:
        if len(expected) != len(actual):
            raise ValueError("word count mismatch")
        references.extend(expected[1:])
        predictions.extend(actual[1:])
    if not references:
        raise ValueError("no internal words")
    return score(references, predictions)
