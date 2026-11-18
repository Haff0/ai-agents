def visible(rows, tenant):
    if not tenant: return []
    return [row for row in rows if row.get('tenant') == tenant]
