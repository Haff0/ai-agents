def order(dependencies):
    remaining = {k: set(v) for k, v in dependencies.items()}
    if any(d not in remaining for deps in remaining.values() for d in deps):
        raise ValueError('unknown dependency')
    result = []
    while remaining:
        ready = sorted(k for k, deps in remaining.items() if not deps)
        if not ready: raise ValueError('cycle')
        name = ready[0]
        result.append(name)
        del remaining[name]
        for deps in remaining.values(): deps.discard(name)
    return result
