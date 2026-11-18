def page(items, number, size):
    if number < 1 or size < 1:
        raise ValueError('invalid pagination')
    return items[(number - 1) * size:number * size]
