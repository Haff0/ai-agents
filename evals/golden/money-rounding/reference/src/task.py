from decimal import Decimal, ROUND_HALF_UP

def total(prices):
    values = [Decimal(p) for p in prices]
    if any(v < 0 or not v.is_finite() for v in values):
        raise ValueError('invalid price')
    return str(sum(values, Decimal('0')).quantize(Decimal('0.01'), rounding=ROUND_HALF_UP))
