import type { ShopProductCardFieldsFragment } from '@mkbj/api-graphql';
import { render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { shopQuery } from '@/lib/graphql';
import HomePage from './page';

vi.mock('@/lib/graphql', () => ({ shopQuery: vi.fn() }));

function product(productId: string, title: string): ShopProductCardFieldsFragment {
    const price = { amount: '2.50', currency: 'USD' };
    return {
        productId,
        title,
        slug: title.toLowerCase().replaceAll(' ', '-'),
        brandId: '10',
        brandName: 'Northwind',
        categoryId: '20',
        variantCount: 1,
        imageUrl: null,
        minPrice: price,
        maxPrice: price,
    };
}

it('keeps only the first placement of each product and omits empty rails', async () => {
    const featured = product('1', 'Tomato Sauce');
    const pasta = product('2', 'Pasta');
    const rice = product('3', 'Rice');
    const tea = product('4', 'Tea');
    const pantry = { key: 'pantry', title: 'Pantry', subtitle: '', categoryId: '20', categorySlug: 'pantry' };

    vi.mocked(shopQuery).mockResolvedValue({
        shopHome: {
            currency: 'USD',
            featuredCategories: [],
            newArrivals: [featured, pasta, rice, pasta],
            bestSellers: [pasta, { ...featured, title: 'Another listing title', slug: 'another-listing-slug' }],
            categorySections: [
                { ...pantry, products: [featured, rice, tea] },
                { ...pantry, key: 'drinks', title: 'Drinks', products: [tea] },
            ],
        },
    });

    render(await HomePage({ searchParams: Promise.resolve({}) }));

    expect(screen.getByRole('link', { name: 'View featured product Tomato Sauce' })).toBeVisible();
    expect(screen.getAllByRole('heading', { level: 3 }).map((heading) => heading.textContent)).toEqual([
        'Pasta',
        'Rice',
        'Tea',
    ]);
    expect(screen.queryByRole('heading', { name: 'Popular right now' })).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Pantry' })).toBeVisible();
    expect(screen.queryByRole('heading', { name: 'Drinks' })).not.toBeInTheDocument();
});
