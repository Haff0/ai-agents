def normalize(names):
    result, seen = [], set()
    for name in names:
        clean = name.strip()
        key = clean.casefold()
        if clean and key not in seen:
            seen.add(key)
            result.append(clean)
    return result
